namespace Re.Application.Diagnostics;

/// <summary>Host containment checks shared by the diagnostics pack catalog and the asset receipt
/// store. A link or reparse point in any component between a candidate path and its trusted root
/// is refused, and a missing component fails closed.</summary>
internal static class DiagnosticPathSafety
{
    internal static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static bool HasReparsePoint(string candidate, string root)
    {
        var current = candidate;
        var comparison = PathComparison;
        while (true)
        {
            try
            {
                var info = new FileInfo(current);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0
                    || info.LinkTarget is not null)
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
            {
                return true;
            }

            if (string.Equals(current, root, comparison))
                return false;
            var parent = Path.GetDirectoryName(current);
            if (parent is null || string.Equals(parent, current, comparison))
                return true;
            if (!string.Equals(parent, root, comparison)
                && !parent.StartsWith(root + Path.DirectorySeparatorChar, comparison))
            {
                return true;
            }
            current = parent;
        }
    }

    internal static bool ExistsOrIsLink(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists || info.LinkTarget is not null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return true;
        }
    }

    internal static bool DirectoryExistsOrIsLink(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.Exists || info.LinkTarget is not null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return true;
        }
    }
}
