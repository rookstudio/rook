using Re.Sandbox.Guest;

namespace Re.LauncherHost;

/// <summary>Shared host-side path checks for sandboxed guest boundaries. Paths must be bounded,
/// absolute and free of control characters, and no existing path component may be a symbolic link
/// or reparse point.</summary>
internal static class GuestSandboxRules
{
    internal const int MaxPathLength = 4096;

    internal static bool TryResolveNoSymlink(string path) =>
        TryResolveNoSymlink(path, out _);

    internal static bool TryResolveNoSymlink(string path, out string full)
    {
        full = string.Empty;
        if (string.IsNullOrWhiteSpace(path)
            || path.Length > MaxPathLength
            || GuestJson.HasControl(path)
            || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        var normalized = Path.GetFullPath(path);
        var root = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(root))
            return false;
        var current = root;
        var parts = normalized[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(current)
                ? new DirectoryInfo(current)
                : new FileInfo(current);
            try
            {
                if (info.LinkTarget is not null)
                    return false;
                if (OperatingSystem.IsWindows()
                    && info.Exists
                    && (info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return false;
            }
            if (!info.Exists)
                break;
        }

        full = normalized;
        return true;
    }

    internal static bool IsContainedUnder(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != ".."
            && !relative.StartsWith(
                ".." + Path.DirectorySeparatorChar,
                StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }
}
