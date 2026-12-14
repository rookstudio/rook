using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Product;

namespace Re.Application.Launching;

/// <summary>Stores bounded combined launch output and its metadata under one runtime directory and
/// implements <see cref="ILaunchSessionOutputs"/>. File names are derived from a hash of the game,
/// instance and session ids, so arbitrary identifiers cannot escape the directory. Writes are
/// temp-file then rename and every file is restricted to the current user where the host supports
/// it. A corrupt or incomplete record is skipped instead of breaking a read.</summary>
public sealed class LaunchSessionOutputStore : ILaunchSessionOutputs
{
    private const int MaximumLogCharacters = 256 * 1024;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _root;
    private readonly string _comparisonRoot;

    /// <summary>Creates a store whose files live under <paramref name="directory"/>.</summary>
    public LaunchSessionOutputStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        _comparisonRoot = _root;
    }

    /// <summary>Writes the bounded combined output log and durable metadata for one session and
    /// returns the output with <see cref="LaunchSessionOutput.Path"/> set to the written log. Any
    /// <see cref="LaunchSessionOutput.Path"/> supplied by the caller is ignored: the store owns
    /// the location so a caller cannot direct a write outside the runtime directory.</summary>
    public async Task<LaunchSessionOutput> RecordAsync(
        LaunchSessionOutput output,
        string? standardOutput,
        string? standardError,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentException.ThrowIfNullOrWhiteSpace(output.GameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(output.SessionId);

        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_root);
        var key = Key(output.GameId, output.InstanceId, output.SessionId);
        var logName = key + ".log";
        var logPath = Path.Combine(_root, logName);
        var text = CombineLogs(standardOutput, standardError);
        await WriteAtomicAsync(logPath, Utf8.GetBytes(text), ct).ConfigureAwait(false);

        var record = new StoredLaunchSessionOutput(
            output.GameId,
            output.InstanceId,
            output.SessionId,
            logName,
            output.ExitCode,
            output.StartedAt,
            output.EndedAt,
            output.Error,
            DateTimeOffset.UtcNow);
        var metadata = JsonSerializer.SerializeToUtf8Bytes(record, Json);
        var metadataPath = Path.Combine(_root, key + ".json");
        await WriteAtomicAsync(metadataPath, metadata, ct).ConfigureAwait(false);
        return output with { Path = logPath };
    }

    /// <inheritdoc />
    public async Task<LaunchSessionOutput?> LatestAsync(
        string gameId,
        string? instanceId = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(gameId) || !Directory.Exists(_root))
            return null;

        IReadOnlyList<string> files;
        try
        {
            files = Directory.EnumerateFiles(_root, "*.json", SearchOption.TopDirectoryOnly)
                .ToArray();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        StoredLaunchSessionOutput? newest = null;
        string? newestLog = null;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            StoredLaunchSessionOutput? stored;
            try
            {
                var bytes = await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false);
                stored = JsonSerializer.Deserialize<StoredLaunchSessionOutput>(bytes, Json);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or JsonException
                    or NotSupportedException)
            {
                continue;
            }

            if (stored is null
                || !string.Equals(stored.GameId, gameId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(instanceId)
                && !string.Equals(stored.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryLogPath(stored.LogFile, out var logPath) || !File.Exists(logPath))
                continue;

            if (newest is null || Compare(stored, newest) > 0)
            {
                newest = stored;
                newestLog = logPath;
            }
        }

        return newest is null || newestLog is null
            ? null
            : new LaunchSessionOutput(
                newest.GameId,
                newest.InstanceId,
                newest.SessionId,
                newestLog,
                newest.ExitCode,
                newest.StartedAt,
                newest.EndedAt,
                newest.Error);
    }

    private bool TryLogPath(string? fileName, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(fileName)
            || !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)
            || fileName.Contains('/')
            || fileName.Contains('\\')
            || fileName is "." or "..")
        {
            return false;
        }

        var full = Path.GetFullPath(Path.Combine(_root, fileName));
        var directory = Path.GetDirectoryName(full);
        if (!string.Equals(
            directory,
            _comparisonRoot,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return false;
        }

        path = full;
        return true;
    }

    private async Task WriteAtomicAsync(string destination, byte[] bytes, CancellationToken ct)
    {
        var temporary = Path.Combine(
            _root, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, ct).ConfigureAwait(false);
            RestrictToUser(temporary);
            File.Move(temporary, destination, overwrite: true);
            RestrictToUser(destination);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void RestrictToUser(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string Key(string gameId, string? instanceId, string sessionId)
    {
        var bytes = Encoding.UTF8.GetBytes(
            gameId + "\0" + (instanceId ?? string.Empty) + "\0" + sessionId);
        return Convert.ToHexString(SHA256.HashData(bytes))[..32].ToLowerInvariant();
    }

    private static string CombineLogs(string? standardOutput, string? standardError)
    {
        var stdout = standardOutput ?? string.Empty;
        var stderr = standardError ?? string.Empty;
        string combined;
        if (stdout.Length == 0)
        {
            combined = stderr;
        }
        else if (stderr.Length == 0)
        {
            combined = stdout;
        }
        else
        {
            combined = stdout
                + (stdout.EndsWith('\n') ? string.Empty : "\n")
                + "--- stderr ---\n"
                + stderr;
        }

        if (combined.Length <= MaximumLogCharacters)
            return combined;
        return "…" + combined[^(MaximumLogCharacters - 1)..];
    }

    private static int Compare(StoredLaunchSessionOutput left, StoredLaunchSessionOutput right)
    {
        var result = left.StartedAt.CompareTo(right.StartedAt);
        if (result != 0)
            return result;
        result = Nullable.Compare(left.EndedAt, right.EndedAt);
        if (result != 0)
            return result;
        result = left.RecordedAt.CompareTo(right.RecordedAt);
        return result != 0
            ? result
            : StringComparer.Ordinal.Compare(left.SessionId, right.SessionId);
    }
}

internal sealed record StoredLaunchSessionOutput(
    string GameId,
    string? InstanceId,
    string SessionId,
    string LogFile,
    int? ExitCode,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    string? Error,
    DateTimeOffset RecordedAt);
