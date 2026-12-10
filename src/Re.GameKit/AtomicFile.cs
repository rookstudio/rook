using System.Security.Cryptography;
using System.Text.Json;

namespace Re.GameKit;

/// <summary>Small, durable file writes: a sibling temporary file, an optional Unix mode, a flush
/// and one rename. A reader never observes a half-written document at the destination.</summary>
public static class AtomicFile
{
    /// <summary>The JSON options the kit writes by default. Callers that own a wire format pass
    /// their own options instead.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    /// <summary>Writes bytes through a sibling temporary file and replaces the destination.
    /// On Linux the final file is published by <see cref="ConfinedFileSet"/> through a no-follow
    /// parent descriptor; the parent directory is the caller-selected root. The destination is
    /// replaced even when it is a symbolic link, and no write follows the link.</summary>
    public static void Write(
        string path,
        ReadOnlySpan<byte> bytes,
        UnixFileMode? mode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full)
            ?? throw new ArgumentException("The path has no parent directory.", nameof(path));
        if (OperatingSystem.IsLinux())
        {
            var effective = mode ?? ExistingMode(full);
            using var set = new ConfinedFileSet(directory);
            set.Write(Path.GetFileName(full), bytes, effective);
            set.Commit();
            return;
        }
        Directory.CreateDirectory(directory);
        var temporary = Temporary(path);
        try
        {
            using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            ApplyMode(temporary, path, mode);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Asynchronously writes bytes through a sibling temporary file.</summary>
    public static async Task WriteAsync(
        string path,
        ReadOnlyMemory<byte> bytes,
        UnixFileMode? mode = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full)
            ?? throw new ArgumentException("The path has no parent directory.", nameof(path));
        if (OperatingSystem.IsLinux())
        {
            var effective = mode ?? ExistingMode(full);
            using var set = new ConfinedFileSet(directory);
            set.Write(Path.GetFileName(full), bytes.Span, effective);
            await set.CommitAsync(ct).ConfigureAwait(false);
            return;
        }
        Directory.CreateDirectory(directory);
        var temporary = Temporary(path);
        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            ApplyMode(temporary, path, mode);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Serializes one value and writes it atomically.</summary>
    public static void WriteJson<T>(
        string path,
        T value,
        JsonSerializerOptions? options = null,
        UnixFileMode? mode = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        Write(path, JsonSerializer.SerializeToUtf8Bytes(value, options ?? JsonOptions), mode);
    }

    /// <summary>Serializes one value and writes it atomically.</summary>
    public static Task WriteJsonAsync<T>(
        string path,
        T value,
        JsonSerializerOptions? options = null,
        UnixFileMode? mode = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        return WriteAsync(
            path,
            JsonSerializer.SerializeToUtf8Bytes(value, options ?? JsonOptions),
            mode,
            ct);
    }

    /// <summary>Reads a JSON document, returning the default when the file is absent. Malformed or
    /// incompatible content throws; silently discarding durable state would be worse.</summary>
    public static T? ReadJson<T>(string path, JsonSerializerOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return File.Exists(path)
            ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), options ?? JsonOptions)
            : default;
    }

    /// <summary>Asynchronously reads a JSON document, returning the default when absent.</summary>
    public static async Task<T?> ReadJsonAsync<T>(
        string path,
        JsonSerializerOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            return default;
        var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(text, options ?? JsonOptions);
    }

    /// <summary>Hashes a file with SHA-256 and returns lower-case hexadecimal.</summary>
    public static async Task<string> Sha256Async(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Hashes a file with SHA-256 and returns lower-case hexadecimal.</summary>
    public static string Sha256File(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>Hashes bytes with SHA-256 and returns lower-case hexadecimal.</summary>
    public static string Sha256(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Temporary(string path) =>
        Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(path))!,
            "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("n") + ".tmp");

    private static UnixFileMode? ExistingMode(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path))
            return null;
        try
        {
            return File.GetUnixFileMode(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void ApplyMode(string temporary, string destination, UnixFileMode? mode)
    {
        if (OperatingSystem.IsWindows())
            return;
        if (mode is { } requested)
        {
            File.SetUnixFileMode(temporary, requested);
            return;
        }
        if (File.Exists(destination))
        {
            try
            {
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(destination));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The destination mode is advisory; the atomic replace still succeeds.
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort: the original failure is the useful diagnostic.
        }
    }
}
