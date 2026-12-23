using Re.Abi;
using Re.Platform.Local.Sandbox;

namespace Re.LauncherHost;

/// <summary>Operation path scope built from one guest module session's host-resolved sandbox
/// roots. Readable paths stay under the declared read/write roots, the host writable roots and
/// the read-only module snapshot; writable paths stay under the writable roots only. Every
/// existing path component is checked for symbolic links and reparse points.</summary>
internal sealed class GuestExtensionOperationPathScope : IExtensionOperationScope
{
    internal const int MaxPathLength = 4096;

    private readonly IReadOnlyList<string> _readableRoots;
    private readonly IReadOnlyList<string> _writableRoots;

    internal GuestExtensionOperationPathScope(
        IEnumerable<string> readableRoots,
        IEnumerable<string> writableRoots)
    {
        ArgumentNullException.ThrowIfNull(readableRoots);
        ArgumentNullException.ThrowIfNull(writableRoots);
        _readableRoots = NormalizeRoots(readableRoots);
        _writableRoots = NormalizeRoots(writableRoots);
    }

    internal static GuestExtensionOperationPathScope FromLaunch(SandboxGuestModule launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        var readable = new List<string>();
        var writable = new List<string>();
        foreach (var root in launch.ResolvedRoots.Values)
            readable.Add(root);
        foreach (var roots in launch.ResolvedAdditionalRoots.Values)
        {
            if (roots is null)
                continue;
            foreach (var root in roots)
                readable.Add(root);
        }
        foreach (var root in launch.ResolvedWritableRoots.Values)
        {
            readable.Add(root);
            writable.Add(root);
        }
        if (!launch.HostWritableRoots.IsDefaultOrEmpty)
        {
            foreach (var root in launch.HostWritableRoots)
            {
                readable.Add(root);
                writable.Add(root);
            }
        }
        if (!string.IsNullOrWhiteSpace(launch.SnapshotDirectory))
            readable.Add(launch.SnapshotDirectory);
        foreach (var (name, root) in launch.ResolvedRoots)
        {
            var grant = launch.Grants.Roots.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.Ordinal));
            if (grant is not null
                && string.Equals(grant.Access, "write", StringComparison.Ordinal))
            {
                writable.Add(root);
            }
        }
        foreach (var (name, roots) in launch.ResolvedAdditionalRoots)
        {
            if (roots is null)
                continue;
            var grant = launch.Grants.Roots.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.Ordinal));
            if (grant is null
                || !string.Equals(grant.Access, "write", StringComparison.Ordinal))
            {
                continue;
            }
            foreach (var root in roots)
                writable.Add(root);
        }
        return new GuestExtensionOperationPathScope(readable, writable);
    }

    public string ResolveReadableFile(string path)
    {
        var full = NormalizeCandidate(path);
        EnsureNoSymlinkTraversal(full, out _, out _);
        EnsureContained(full, _readableRoots);
        if (!File.Exists(full))
            throw Denied("The requested readable file does not exist.");
        return full;
    }

    public string ResolveReadableDirectory(string path)
    {
        var full = NormalizeCandidate(path);
        EnsureNoSymlinkTraversal(full, out _, out _);
        EnsureContained(full, _readableRoots);
        if (!Directory.Exists(full))
            throw Denied("The requested readable directory does not exist.");
        return full;
    }

    public string ResolveWritableFile(string path)
    {
        var full = NormalizeCandidate(path);
        EnsureNoSymlinkTraversal(full, out var nearestExisting, out var nearestIsDirectory);
        EnsureContained(full, _writableRoots);
        if (Directory.Exists(full))
            throw Denied("The requested writable file target is a directory.");
        if (!File.Exists(full))
        {
            if (string.Equals(nearestExisting, full, StringComparison.Ordinal)
                || !nearestIsDirectory)
            {
                throw Denied("The writable file parent is not a directory.");
            }
        }
        return full;
    }

    public string ResolveWritableDirectory(string path)
    {
        var full = NormalizeCandidate(path);
        EnsureNoSymlinkTraversal(full, out var nearestExisting, out var nearestIsDirectory);
        EnsureContained(full, _writableRoots);
        if (File.Exists(full))
            throw Denied("The requested writable directory target is a file.");
        if (!Directory.Exists(full))
        {
            if (string.Equals(nearestExisting, full, StringComparison.Ordinal)
                || !nearestIsDirectory)
            {
                throw Denied("The writable directory parent is not a directory.");
            }
        }
        return full;
    }

    private static IReadOnlyList<string> NormalizeRoots(IEnumerable<string> roots)
    {
        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)
                || root.Length > MaxPathLength
                || HasControl(root)
                || !Path.IsPathFullyQualified(root))
            {
                continue;
            }
            string full;
            try
            {
                full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }
            if (seen.Add(full))
                normalized.Add(full);
        }
        return normalized;
    }

    private static string NormalizeCandidate(string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.Length > MaxPathLength
            || HasControl(path)
            || !Path.IsPathFullyQualified(path))
        {
            throw Denied("The requested path is invalid.");
        }
        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw Denied("The requested path is invalid.");
        }
        if (full.Length > MaxPathLength)
            throw Denied("The requested path is invalid.");
        return full;
    }

    private static bool HasControl(string value)
    {
        foreach (var character in value)
        {
            if (char.IsControl(character))
                return true;
        }
        return false;
    }

    private static void EnsureNoSymlinkTraversal(
        string full,
        out string nearestExisting,
        out bool nearestIsDirectory)
    {
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
            throw Denied("The requested path is invalid.");
        var current = root;
        nearestExisting = root;
        nearestIsDirectory = Directory.Exists(root);
        var parts = full[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            var isDirectory = Directory.Exists(current);
            FileSystemInfo info = isDirectory
                ? new DirectoryInfo(current)
                : new FileInfo(current);
            bool isLink;
            try
            {
                isLink = info.LinkTarget is not null
                    || (OperatingSystem.IsWindows()
                        && info.Exists
                        && (info.Attributes & FileAttributes.ReparsePoint) != 0);
            }
            catch (Exception exception) when (
                exception is IOException
                    or UnauthorizedAccessException
                    or NotSupportedException)
            {
                throw Denied("The requested path cannot be inspected.");
            }
            if (isLink)
                throw Denied("The requested path traverses a symbolic link.");
            if (!info.Exists)
                break;
            nearestExisting = current;
            nearestIsDirectory = isDirectory;
        }
    }

    private static void EnsureContained(string full, IReadOnlyList<string> roots)
    {
        foreach (var root in roots)
        {
            if (IsWithin(root, full))
                return;
        }
        throw Denied("The requested path is outside the caller's granted roots.");
    }

    private static bool IsWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        if (relative == ".")
            return true;
        if (relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
        {
            return false;
        }
        return true;
    }

    private static UnauthorizedAccessException Denied(string message) => new(message);
}
