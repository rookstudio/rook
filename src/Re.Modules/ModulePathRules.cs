namespace Re.Modules;

/// <summary>Shared release and official-add-on path checks. Containment is component-aware and
/// physical resolution follows link targets without leaving the filesystem error domain.</summary>
internal static class ModulePathRules
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static bool IsStrictlyUnder(string root, string candidate)
    {
        if (string.Equals(candidate, root, PathComparison))
            return false;
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            || root.EndsWith(Path.AltDirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.Length > prefix.Length
            && candidate.StartsWith(prefix, PathComparison);
    }

    internal static bool HasParentSegment(string path)
    {
        foreach (var segment in path.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
                return true;
        }
        return false;
    }

    internal static string? ResolvePhysicalPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
                return null;
            var current = root;
            var segments = full[root.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments)
            {
                var next = Path.Combine(current, segment);
                FileSystemInfo info = Directory.Exists(next)
                    ? new DirectoryInfo(next)
                    : new FileInfo(next);
                if (info.LinkTarget is not null)
                {
                    var target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target is null)
                        return null;
                    current = Path.GetFullPath(target.FullName);
                }
                else
                {
                    current = next;
                }
            }
            return Path.GetFullPath(current);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return null;
        }
    }
}
