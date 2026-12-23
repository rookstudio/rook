using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Product.Api;

namespace Re.Application.Diagnostics;

/// <summary>The bounded, pathless, redacted last-session diagnostics record persisted under
/// <c>&lt;ProductPaths.Data&gt;/diagnostics/last/&lt;hash&gt;.json</c>. It carries no catalog
/// generation, state revision or daemon epoch because those are stamped from the live host when a
/// surface reads the snapshot.</summary>
internal sealed record InstanceDiagnosticsSnapshot(
    int SchemaVersion,
    string GameId,
    string InstanceId,
    string? SessionId,
    int? ExitCode,
    DateTimeOffset GeneratedAt,
    string RuleCatalogDigest,
    IReadOnlyList<InstanceDiagnosticSource> Sources,
    IReadOnlyList<InstanceDiagnosticFinding> Findings,
    IReadOnlyList<string> Warnings,
    bool Truncated,
    int RulesEvaluated,
    int PacksEvaluated,
    int SourcesRead)
{
    /// <summary>Session-stop time captured before any background diagnostic work; primary
    /// per-instance snapshot ordering key so a slower older capture cannot overwrite a newer
    /// one.</summary>
    public DateTimeOffset CapturedAt { get; init; }

    /// <summary>Process-wide monotonic stop ordinal captured before background work; tie-breaks
    /// equal stop timestamps deterministically within the process.</summary>
    public long CaptureOrdinal { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InstanceDiagnosticsSnapshot))]
[JsonSerializable(typeof(InstanceDiagnosticSource))]
[JsonSerializable(typeof(InstanceDiagnosticFinding))]
[JsonSerializable(typeof(InstanceDiagnosticEvidence))]
[JsonSerializable(typeof(NextAction))]
internal sealed partial class DiagnosticSnapshotJsonContext : JsonSerializerContext;

/// <summary>Stores one bounded snapshot per game/instance from a supervised session stop. File
/// names hash the identity so arbitrary ids cannot escape the directory; writes are atomic,
/// restricted to the current user where supported, capped at 64 KiB and pruned to 256 files. A
/// corrupt or mismatched record reads as no snapshot rather than a failure; reads never create
/// directories or files.</summary>
internal sealed class DiagnosticSessionSnapshotStore
{
    internal const int CurrentSchemaVersion = 1;
    internal const int MaximumSnapshotBytes = 64 * 1024;
    internal const int MaximumSnapshots = 256;
    internal const int MaximumSourceViews = 32;
    internal const int MaximumFindings = 100;
    internal const int MaximumEvidencePerFinding = 5;
    internal const int MaximumWarnings = 64;
    internal const int MaximumActionsPerFinding = 4;
    internal const int MaximumTitleCharacters = 300;
    internal const int MaximumDetailCharacters = 1_200;
    internal const int MaximumExcerptCharacters = 500;
    internal const int MaximumWarningCharacters = 300;
    internal const int MaximumActionCharacters = 128;
    internal const int MaximumIdentifierCharacters = 128;

    private static readonly object InstanceWriteLockSync = new();
    private static readonly Dictionary<string, InstanceWriteLock> InstanceWriteLocks =
        new(StringComparer.Ordinal);
    private static readonly TimeSpan SnapshotLockTimeout = TimeSpan.FromSeconds(5);

    private readonly string _root;

    private string SnapshotLockPath => Path.Combine(_root, ".snapshot.lock");
    private string SnapshotOrdinalPath => Path.Combine(_root, ".snapshot.ordinal");

    /// <summary>Creates a snapshot store rooted at <paramref name="directory"/>.</summary>
    internal DiagnosticSessionSnapshotStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
    }

    internal string Root => _root;

    /// <summary>Reserves the next globally monotonic stop ordinal under the cross-process snapshot
    /// mutex. The counter is a separate durable file updated by temp+flush+rename; corrupt,
    /// oversized, partial or missing history fails closed rather than resetting the sequence.</summary>
    internal long ReserveCaptureOrdinal(TimeSpan? lockTimeout = null)
    {
        EnsureRootDirectory();
        var lockExisted = DiagnosticPathSafety.ExistsOrIsLink(SnapshotLockPath);
        using var lockStream = AcquireSnapshotLock(lockTimeout ?? SnapshotLockTimeout);
        long current;
        if (DiagnosticPathSafety.ExistsOrIsLink(SnapshotOrdinalPath))
        {
            current = ReadOrdinalCounter();
        }
        else if (lockExisted)
        {
            throw new IOException("The diagnostics snapshot ordinal state is missing or partial.");
        }
        else
        {
            current = 0;
        }
        if (current >= long.MaxValue - 1)
            throw new IOException("The diagnostics snapshot ordinal sequence is exhausted.");
        var next = current + 1;
        WriteOrdinalCounter(next);
        return next;
    }

    private long ReadOrdinalCounter()
    {
        var path = SnapshotOrdinalPath;
        if (DiagnosticPathSafety.HasReparsePoint(path, _root))
            throw new IOException("The diagnostics snapshot ordinal file is a link.");
        var buffer = new byte[21];
        var read = 0;
        using (var stream = new FileStream(
                   path,
                   FileMode.Open,
                   FileAccess.Read,
                   FileShare.Read,
                   bufferSize: 1,
                   FileOptions.SequentialScan))
        {
            while (read < buffer.Length)
            {
                var count = stream.Read(buffer, read, buffer.Length - read);
                if (count == 0)
                    break;
                read += count;
            }
        }
        if (read is <= 0 or > 20)
            throw new IOException("The diagnostics snapshot ordinal file is corrupt or oversized.");
        for (var index = 0; index < read; index++)
        {
            if (buffer[index] is < (byte)'0' or > (byte)'9')
                throw new IOException("The diagnostics snapshot ordinal file is corrupt.");
        }
        if (!long.TryParse(
                Encoding.ASCII.GetString(buffer, 0, read),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var value)
            || value < 0)
        {
            throw new IOException("The diagnostics snapshot ordinal file is corrupt.");
        }
        return value;
    }

    private void WriteOrdinalCounter(long value)
    {
        var destination = SnapshotOrdinalPath;
        if (DiagnosticPathSafety.ExistsOrIsLink(destination)
            && DiagnosticPathSafety.HasReparsePoint(destination, _root))
        {
            throw new IOException("The diagnostics snapshot ordinal file is a link.");
        }
        foreach (var stale in Directory.EnumerateFiles(_root, ".snapshot.ordinal.*.tmp"))
            TryDelete(stale);
        var temporary = Path.Combine(
            _root,
            ".snapshot.ordinal." + Guid.NewGuid().ToString("n") + ".tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 32,
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = SnapshotFileMode;
            using (var stream = new FileStream(temporary, options))
            {
                var bytes = Encoding.ASCII.GetBytes(
                    value.ToString(CultureInfo.InvariantCulture));
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private void EnsureOrdinalInitializedForWrite(bool lockExisted)
    {
        if (DiagnosticPathSafety.ExistsOrIsLink(SnapshotOrdinalPath))
        {
            _ = ReadOrdinalCounter();
            return;
        }
        if (lockExisted)
            throw new IOException("The diagnostics snapshot ordinal state is missing or partial.");
        WriteOrdinalCounter(0);
    }

    /// <summary>Computes the stable snapshot file path for one game/instance identity.</summary>
    internal string PathFor(string gameId, string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        var bytes = Encoding.UTF8.GetBytes(gameId + "\0" + instanceId);
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..32].ToLowerInvariant();
        return Path.Combine(_root, hash + ".json");
    }

    /// <summary>Reads the persisted snapshot, or null when it is absent, corrupt, oversized,
    /// linked or belongs to a different identity.</summary>
    internal InstanceDiagnosticsSnapshot? Read(string gameId, string instanceId)
    {
        if (!IsValidIdentifier(gameId) || !IsValidIdentifier(instanceId))
            return null;
        if (!Directory.Exists(_root) || DiagnosticPathSafety.HasReparsePoint(_root, _root))
            return null;
        var path = PathFor(gameId, instanceId);
        if (!File.Exists(path) || DiagnosticPathSafety.HasReparsePoint(path, _root))
            return null;
        try
        {
            var info = new FileInfo(path);
            if (info.Length is <= 0 or > MaximumSnapshotBytes)
                return null;
            var bytes = File.ReadAllBytes(path);
            var snapshot = JsonSerializer.Deserialize(
                bytes,
                DiagnosticSnapshotJsonContext.Default.InstanceDiagnosticsSnapshot);
            if (snapshot is null
                || snapshot.SchemaVersion != CurrentSchemaVersion
                || !string.Equals(snapshot.GameId, gameId, StringComparison.Ordinal)
                || !string.Equals(snapshot.InstanceId, instanceId, StringComparison.Ordinal)
                || !IsValid(snapshot))
            {
                return null;
            }
            return snapshot;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or NotSupportedException
            or DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Writes one bounded snapshot atomically over the previous record for the same
    /// identity and prunes the directory to the retained count.</summary>
    internal void Write(InstanceDiagnosticsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!IsValidIdentifier(snapshot.GameId) || !IsValidIdentifier(snapshot.InstanceId))
            throw new ArgumentException("A snapshot identity is invalid.", nameof(snapshot));

        var prepared = Prepare(snapshot);
        var bytes = SerializeWithinBudget(ref prepared);
        var destination = PathFor(prepared.GameId, prepared.InstanceId);
        var writeLock = RentInstanceWriteLock(destination);
        try
        {
            lock (writeLock.Sync)
            {
                EnsureRootDirectory();
                var lockExisted = DiagnosticPathSafety.ExistsOrIsLink(SnapshotLockPath);
                using var crossProcess = AcquireSnapshotLock(SnapshotLockTimeout);
                EnsureOrdinalInitializedForWrite(lockExisted);
                var existing = Read(prepared.GameId, prepared.InstanceId);
                if (existing is not null && IsOlder(prepared, existing))
                    return;
                if (DiagnosticPathSafety.HasReparsePoint(_root, _root))
                    throw new IOException("The diagnostics snapshot directory is a link.");
                if (File.Exists(destination)
                    && DiagnosticPathSafety.HasReparsePoint(destination, _root))
                {
                    throw new IOException("The diagnostics snapshot file is a link.");
                }
                var temporary = Path.Combine(
                    _root,
                    "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("n") + ".tmp");
                try
                {
                    WriteTemporaryFile(temporary, bytes);
                    File.Move(temporary, destination, overwrite: true);
                }
                finally
                {
                    TryDelete(temporary);
                }
                Prune();
            }
        }
        finally
        {
            ReturnInstanceWriteLock(destination, writeLock);
        }
    }

    private static InstanceWriteLock RentInstanceWriteLock(string destination)
    {
        lock (InstanceWriteLockSync)
        {
            if (!InstanceWriteLocks.TryGetValue(destination, out var entry))
            {
                entry = new InstanceWriteLock();
                InstanceWriteLocks.Add(destination, entry);
            }
            entry.References++;
            return entry;
        }
    }

    private static void ReturnInstanceWriteLock(string destination, InstanceWriteLock entry)
    {
        lock (InstanceWriteLockSync)
        {
            if (--entry.References == 0)
                InstanceWriteLocks.Remove(destination);
        }
    }

    private sealed class InstanceWriteLock
    {
        internal readonly object Sync = new();
        internal int References;
    }

    private FileStream AcquireSnapshotLock(TimeSpan timeout)
    {
        var lockPath = SnapshotLockPath;
        var started = Stopwatch.StartNew();
        while (true)
        {
            if (DiagnosticPathSafety.ExistsOrIsLink(lockPath)
                && DiagnosticPathSafety.HasReparsePoint(lockPath, _root))
            {
                throw new IOException("The diagnostics snapshot lock file is a link.");
            }
            FileStream? stream = null;
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.OpenOrCreate,
                    Access = FileAccess.ReadWrite,
                    Share = FileShare.None,
                    BufferSize = 1,
                };
                if (!OperatingSystem.IsWindows())
                    options.UnixCreateMode = SnapshotFileMode;
                stream = new FileStream(lockPath, options);
            }
            catch (IOException) when (started.Elapsed < timeout)
            {
                Thread.Sleep(15);
                continue;
            }
            catch (IOException exception)
            {
                throw new IOException(
                    "Another process holds the diagnostics snapshot lock.", exception);
            }
            try
            {
                ValidateOpenedSnapshotLock(stream, lockPath, _root);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(stream.SafeFileHandle, SnapshotFileMode);
                stream.SetLength(0);
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
    }

    /// <summary>Best-effort post-open validation for the cross-process mutex handle: rejects a
    /// linked path or a path/handle swap after OpenOrCreate, including /proc/self/fd identity
    /// resolution on Linux when available.</summary>
    internal static void ValidateOpenedSnapshotLock(
        FileStream stream,
        string lockPath,
        string root)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(lockPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        try
        {
            if (DiagnosticPathSafety.ExistsOrIsLink(lockPath)
                && DiagnosticPathSafety.HasReparsePoint(lockPath, root))
            {
                throw new IOException("The diagnostics snapshot lock file is a link.");
            }
            var attributes = File.GetAttributes(lockPath);
            if ((attributes & (FileAttributes.Directory
                | FileAttributes.Device
                | FileAttributes.ReparsePoint)) != 0)
            {
                throw new IOException("The diagnostics snapshot lock path is not a regular file.");
            }
            var info = new FileInfo(lockPath);
            if (info.LinkTarget is not null)
                throw new IOException("The diagnostics snapshot lock file is a link.");
            if (OperatingSystem.IsLinux())
            {
                string? openedPath = null;
                try
                {
                    var descriptor = (int)stream.SafeFileHandle.DangerousGetHandle();
                    openedPath = File.ResolveLinkTarget(
                            $"/proc/self/fd/{descriptor}",
                            returnFinalTarget: true)
                        ?.FullName;
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or NotSupportedException)
                {
                }
                if (openedPath is not null
                    && !string.Equals(
                        Path.GetFullPath(openedPath),
                        Path.GetFullPath(lockPath),
                        DiagnosticPathSafety.PathComparison))
                {
                    throw new IOException(
                        "The diagnostics snapshot lock handle does not match the lock path.");
                }
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException
            or DirectoryNotFoundException)
        {
            throw new IOException(
                "The diagnostics snapshot lock file disappeared after opening.",
                exception);
        }
    }

    private static bool IsOlder(
        InstanceDiagnosticsSnapshot incoming,
        InstanceDiagnosticsSnapshot existing)
    {
        var timestamp = incoming.CapturedAt.CompareTo(existing.CapturedAt);
        if (timestamp != 0)
            return timestamp < 0;
        var ordinal = incoming.CaptureOrdinal.CompareTo(existing.CaptureOrdinal);
        if (ordinal != 0)
            return ordinal < 0;
        return string.CompareOrdinal(
            incoming.SessionId ?? string.Empty,
            existing.SessionId ?? string.Empty) < 0;
    }

    private void EnsureRootDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_root);
            return;
        }
        Directory.CreateDirectory(_root, SnapshotDirectoryMode);
        if (DiagnosticPathSafety.HasReparsePoint(_root, _root))
            throw new IOException("The diagnostics snapshot directory is a link.");
        File.SetUnixFileMode(_root, SnapshotDirectoryMode);
    }

    private static void WriteTemporaryFile(string path, byte[] bytes)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = SnapshotFileMode;
        using var stream = new FileStream(path, options);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private const UnixFileMode SnapshotDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode SnapshotFileMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static InstanceDiagnosticsSnapshot Prepare(InstanceDiagnosticsSnapshot snapshot) =>
        DiagnosticProjection.PrepareSnapshot(snapshot);

    private static byte[] SerializeWithinBudget(ref InstanceDiagnosticsSnapshot snapshot)
    {
        var bytes = Serialize(snapshot);
        while (bytes.Length > MaximumSnapshotBytes)
        {
            if (snapshot.Findings.Count > 0)
            {
                snapshot = snapshot with
                {
                    Findings = snapshot.Findings.Take(snapshot.Findings.Count - 1).ToArray(),
                    Truncated = true,
                };
            }
            else if (snapshot.Warnings.Count > 0)
            {
                snapshot = snapshot with
                {
                    Warnings = snapshot.Warnings.Take(snapshot.Warnings.Count - 1).ToArray(),
                    Truncated = true,
                };
            }
            else if (snapshot.Sources.Count > 0)
            {
                snapshot = snapshot with
                {
                    Sources = snapshot.Sources.Take(snapshot.Sources.Count - 1).ToArray(),
                    Truncated = true,
                };
            }
            else
            {
                break;
            }
            bytes = Serialize(snapshot);
        }
        if (bytes.Length > MaximumSnapshotBytes)
            throw new IOException("The diagnostics snapshot exceeds its byte bound.");
        return bytes;
    }

    private static byte[] Serialize(InstanceDiagnosticsSnapshot snapshot) =>
        JsonSerializer.SerializeToUtf8Bytes(
            snapshot,
            DiagnosticSnapshotJsonContext.Default.InstanceDiagnosticsSnapshot);

    private static bool IsValid(InstanceDiagnosticsSnapshot snapshot)
    {
        if (!IsValidIdentifier(snapshot.GameId) || !IsValidIdentifier(snapshot.InstanceId))
            return false;
        if (snapshot.CaptureOrdinal < 0)
            return false;
        if (snapshot.SessionId is { Length: > 128 })
            return false;
        if (snapshot.RuleCatalogDigest is null || snapshot.RuleCatalogDigest.Length > 128)
            return false;
        if (snapshot.Sources is null || snapshot.Sources.Count > MaximumSourceViews)
            return false;
        if (snapshot.Findings is null || snapshot.Findings.Count > MaximumFindings)
            return false;
        if (snapshot.Warnings is null || snapshot.Warnings.Count > MaximumWarnings)
            return false;
        if (snapshot.Warnings.Any(warning => warning is null || warning.Length > MaximumWarningCharacters))
            return false;
        foreach (var source in snapshot.Sources)
        {
            if (source is null
                || source.Id is not { Length: > 0 and <= 128 }
                || !DiagnosticProjection.IsKnownSourceKind(source.Kind)
                || source.DisplayName is null
                || source.DisplayName.Length > DiagnosticProjection.MaximumDisplayNameCharacters)
            {
                return false;
            }
        }
        foreach (var finding in snapshot.Findings)
        {
            if (finding is null
                || finding.Code is not { Length: > 0 and <= 128 }
                || !Enum.IsDefined(finding.Severity)
                || finding.Title is null
                || finding.Title.Length > MaximumTitleCharacters
                || finding.Detail is null
                || finding.Detail.Length > MaximumDetailCharacters
                || finding.Evidence is null
                || finding.Evidence.Count > MaximumEvidencePerFinding
                || !double.IsFinite(finding.Confidence)
                || finding.Confidence is < 0 or > 1
                || finding.TitleKey is { Length: > 256 }
                || finding.DetailKey is { Length: > 256 }
                || finding.PackId is { Length: > DiagnosticProjection.MaximumPackIdCharacters })
            {
                return false;
            }
            if (finding.Actions is { } actions)
            {
                if (actions.Count > MaximumActionsPerFinding)
                    return false;
                foreach (var action in actions)
                {
                    if (!DiagnosticProjection.IsValidAction(action))
                        return false;
                }
            }
            foreach (var evidence in finding.Evidence)
            {
                if (evidence is null
                    || evidence.SourceId is not { Length: > 0 and <= 128 }
                    || evidence.Excerpt is null
                    || evidence.Excerpt.Length > MaximumExcerptCharacters
                    || evidence.Line is < 0)
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static bool IsValidIdentifier(string? value) =>
        value is { Length: > 0 and <= MaximumIdentifierCharacters }
        && !string.IsNullOrWhiteSpace(value)
        && !value.Any(char.IsControl);

    private void Prune()
    {
        try
        {
            var files = Directory.EnumerateFiles(_root, "*.json", SearchOption.TopDirectoryOnly)
                .Where(path => IsSnapshotFileName(Path.GetFileName(path)))
                .Where(path => !DiagnosticPathSafety.HasReparsePoint(path, _root))
                .Select(path => new FileInfo(path))
                .OrderBy(file => file.LastWriteTimeUtc)
                .ThenBy(file => file.Name, StringComparer.Ordinal)
                .ToArray();
            if (files.Length <= MaximumSnapshots)
                return;
            foreach (var file in files.Take(files.Length - MaximumSnapshots))
            {
                try
                {
                    file.Delete();
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
        }
    }

    private static bool IsSnapshotFileName(string? fileName) =>
        fileName is { Length: 37 }
        && fileName.EndsWith(".json", StringComparison.Ordinal)
        && fileName[..32].All(char.IsAsciiHexDigitLower);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
