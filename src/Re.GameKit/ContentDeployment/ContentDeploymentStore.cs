using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Product;

namespace Re.GameKit;

/// <summary>One file the deployment owns. Paths are relative with forward slashes; no absolute
/// source path is recorded, so a state directory can move between hosts.</summary>
internal sealed record ContentLockedFile(
    string EntryId,
    string RootId,
    string RelativePath,
    string Sha256,
    long Size,
    DateTimeOffset ModifiedUtc,
    string Origin);

/// <summary>An empty folder the deployment created.</summary>
internal sealed record ContentLockedDirectory(string RootId, string RelativePath);

/// <summary>A file moved aside because it was foreign or edited. <see cref="BackupPath"/> is
/// relative to the state directory; restore only runs when the target is absent and the recorded
/// size and SHA-256 still match the bytes on disk. Records written before those fields existed
/// load for compatibility but are refused at restore time rather than trusted blindly.</summary>
internal sealed record ContentLockedBackup(
    string RootId,
    string RelativePath,
    string BackupPath,
    DateTimeOffset CreatedUtc,
    long Size = 0,
    string? Sha256 = null,
    bool IsSymbolicLink = false);

/// <summary>The durable ownership record. It is the only answer to "which files are ours"; losing
/// it turns every owned file into a foreign file that must be backed up, never deleted.</summary>
internal sealed record ContentDeploymentLockfile(
    int Version,
    string InstanceId,
    string Method,
    IReadOnlyList<ContentLockedFile> Files,
    IReadOnlyList<ContentLockedBackup> Backups)
{
    /// <summary>The apply attempt that wrote this record. Recovery compares it with the journal's
    /// operation id: equality means the record is the commit point even if the close line is
    /// missing. Null for records written before this field existed.</summary>
    public string? OperationId { get; init; }

    /// <summary>Empty folders the deployment created, deepest last, so purge can restore the tree.</summary>
    public IReadOnlyList<ContentLockedDirectory> Directories { get; init; } = [];

    internal const int SchemaVersion = 1;

    internal static ContentDeploymentLockfile Empty(string instanceId, string method) =>
        new(SchemaVersion, instanceId, method, [], []);
}

/// <summary>Reads, writes and hashes the ownership record. A malformed record fails closed: the
/// engine refuses instead of overwriting evidence it cannot interpret.</summary>
internal static class ContentDeploymentStore
{
    internal const string LockfileName = "lockfile.json";
    internal const string JournalName = "deployment.journal.jsonl";
    internal const string LockName = "deployment.lock";
    internal const string BackupDirectory = "backups";

    private static readonly JsonSerializerOptions CanonicalOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = false };

    internal static ContentDeploymentLockfile Read(string stateDirectory, string instanceId)
    {
        var path = Path.Combine(stateDirectory, LockfileName);
        if (!File.Exists(path))
            return ContentDeploymentLockfile.Empty(instanceId, ContentDeploymentMethods.Auto);

        ContentDeploymentLockfile? record;
        try
        {
            record = JsonSerializer.Deserialize<ContentDeploymentLockfile>(
                RegularFile.ReadAllText(path), AtomicFile.JsonOptions);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            throw Invalid($"The lockfile '{path}' cannot be read: {exception.Message}");
        }

        if (record is null
            || record.Version != ContentDeploymentLockfile.SchemaVersion
            || string.IsNullOrWhiteSpace(record.InstanceId)
            || record.Files is null
            || record.Backups is null
            || record.Directories is null
            || record.Files.Any(file => !Valid(file))
            || record.Backups.Any(backup => !Valid(backup))
            || record.Directories.Any(directory =>
                string.IsNullOrWhiteSpace(directory.RootId)
                || !PathSafety.TryRelative(directory.RelativePath, out var normalized)
                || !string.Equals(normalized, directory.RelativePath, StringComparison.Ordinal)))
        {
            throw Invalid($"The lockfile '{path}' is malformed; refusing to overwrite it.");
        }

        return record;
    }

    /// <summary>Replaces the record through a fsynced sibling and one rename, so a crash leaves
    /// either the old record or the new one, never a torn document.</summary>
    internal static string Write(
        string stateDirectory,
        ContentDeploymentLockfile lockfile,
        bool delete = false)
    {
        var path = Path.Combine(stateDirectory, LockfileName);
        if (delete)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                DurableFileSystem.FlushDirectory(stateDirectory);
            }
            return string.Empty;
        }

        Directory.CreateDirectory(stateDirectory);
        var temporary = path + "." + Guid.NewGuid().ToString("n") + ".tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(lockfile, AtomicFile.JsonOptions);
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            DurableFileSystem.FlushDirectory(stateDirectory);
        }
        finally
        {
            TryDelete(temporary);
        }

        return Revision(lockfile.Files);
    }

    /// <summary>SHA-256 of the canonical file list, sorted by root id then path. The revision names
    /// the ownership set, not the placement moment: a touch or a re-link of the same bytes keeps
    /// the revision, so drift detection compares content and ownership, not timestamps.</summary>
    internal static string Revision(IReadOnlyList<ContentLockedFile> files) =>
        Revision(files.Select(Canonical));

    internal static string Revision(IEnumerable<ContentDeploymentFile> files) =>
        Revision(files.Select(file => new CanonicalFile(
            file.EntryId,
            file.Target.RootId,
            file.Target.RelativePath,
            file.Sha256.ToLowerInvariant(),
            file.Size,
            file.Origin)));

    private static string Revision(IEnumerable<CanonicalFile> files)
    {
        var ordered = files
            .OrderBy(file => file.RootId, StringComparer.Ordinal)
            .ThenBy(file => file.RelativePath, StringComparer.Ordinal);
        var json = JsonSerializer.Serialize(ordered, CanonicalOptions);
        return Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)));
    }

    private static CanonicalFile Canonical(ContentLockedFile file) =>
        new(
            file.EntryId,
            file.RootId,
            file.RelativePath,
            file.Sha256.ToLowerInvariant(),
            file.Size,
            file.Origin);

    private sealed record CanonicalFile(
        string EntryId,
        string RootId,
        string RelativePath,
        string Sha256,
        long Size,
        string Origin);

    internal static string BackupRelative(string operationId, int index) =>
        $"{BackupDirectory}/{operationId}/{index.ToString(CultureInfo.InvariantCulture)}";

    internal static string BackupFull(string stateDirectory, string relative)
    {
        if (!PathSafety.TryRelative(relative, out var normalized)
            || !string.Equals(
                normalized, relative.Replace('\\', '/'), StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PathEscape,
                $"The undo path '{relative}' is not a safe relative path.");
        }

        var root = Path.GetFullPath(stateDirectory);
        var full = Path.GetFullPath(Path.Combine(
            root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!PathSafety.IsWithin(root, full))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.PathEscape,
                $"The undo path '{relative}' escapes '{root}'.");
        }

        var current = root;
        foreach (var segment in Path.GetRelativePath(root, full).Split(
            Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!Directory.Exists(current) && !File.Exists(current)
                && new FileInfo(current).LinkTarget is null)
            {
                break;
            }
            if (new DirectoryInfo(current).LinkTarget is not null
                || new FileInfo(current).LinkTarget is not null)
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.PathEscape,
                    $"The undo path '{relative}' crosses a symbolic link.");
            }
        }

        return full;
    }

    private static bool Valid(ContentLockedFile file) =>
        !string.IsNullOrWhiteSpace(file.EntryId)
        && !string.IsNullOrWhiteSpace(file.RootId)
        && PathSafety.TryRelative(file.RelativePath, out var normalized)
        && string.Equals(normalized, file.RelativePath, StringComparison.Ordinal)
        && file.Sha256 is { Length: 64 }
        && file.Size >= 0;

    private static bool Valid(ContentLockedBackup backup) =>
        !string.IsNullOrWhiteSpace(backup.RootId)
        && PathSafety.TryRelative(backup.RelativePath, out _)
        && PathSafety.TryRelative(backup.BackupPath, out _)
        && backup.Size >= 0
        && (backup.Sha256 is null
            || (backup.Sha256.Length == 64
                && backup.Sha256.All(Uri.IsHexDigit)));

    private static ContentCapabilityException Invalid(string message) =>
        new(ContentDeploymentErrorCodes.LockfileInvalid, message);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A stale temporary file is harmless and a later write replaces it.
        }
    }
}

/// <summary>The recorded fingerprint of a moved-aside backup. Regular files are hashed by content;
/// symlinks are hashed by their link target string and tagged so a record cannot be swapped
/// between a link and a regular file without failing verification.</summary>
internal sealed record ContentFileIntegrity(long Size, string Sha256, bool IsSymbolicLink);

internal static class ContentBackupIntegrity
{
    internal static ContentFileIntegrity Capture(string path)
    {
        string? linkTarget;
        try
        {
            linkTarget = new FileInfo(path).LinkTarget;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            throw new IOException($"'{path}' cannot be inspected: {exception.Message}", exception);
        }

        if (linkTarget is not null)
        {
            var targetBytes = Encoding.UTF8.GetBytes(linkTarget);
            return new ContentFileIntegrity(
                targetBytes.LongLength,
                AtomicFile.Sha256(targetBytes),
                IsSymbolicLink: true);
        }
        if (Directory.Exists(path))
            throw new IOException($"'{path}' is a directory, not a file backup.");
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new IOException($"'{path}' does not exist.");
        return new ContentFileIntegrity(
            info.Length,
            AtomicFile.Sha256File(path),
            IsSymbolicLink: false);
    }

    internal static bool Matches(ContentLockedBackup backup, ContentFileIntegrity actual) =>
        backup.Sha256 is { Length: 64 } expected
        && backup.Size == actual.Size
        && backup.IsSymbolicLink == actual.IsSymbolicLink
        && string.Equals(expected, actual.Sha256, StringComparison.OrdinalIgnoreCase);
}
