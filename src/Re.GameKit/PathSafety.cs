using System.Text;

namespace Re.GameKit;

/// <summary>Platform-neutral relative-path and file-name rules. Archive entries, mod names and
/// instance ids have different grammars, so callers choose the check instead of sharing one loose
/// predicate.</summary>
public static class PathSafety
{
    /// <summary>The longest relative path this kit accepts.</summary>
    public const int MaxRelativeLength = 4096;

    /// <summary>Normalizes an archive or relative path and rejects escapes. The result always uses
    /// <c>/</c> as its separator, so it is stable across platforms.</summary>
    public static bool TryRelative(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        if (value.Length > MaxRelativeLength)
            return false;

        var text = value.Replace('\\', '/');
        if (text.StartsWith('/') || text.StartsWith('~'))
            return false;
        if (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':')
            return false;

        var segments = text.Split('/');
        var kept = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment == ".")
                continue;
            if (segment == "..")
                return false;
            if (!IsSafeSegment(segment))
                return false;
            kept.Add(segment);
        }

        if (kept.Count == 0)
            return false;
        normalized = string.Join('/', kept);
        return true;
    }

    /// <summary>Returns the normalized relative path or throws a <see cref="PathSafetyException"/>
    /// naming the rejected value.</summary>
    public static string Relative(string value)
    {
        if (!TryRelative(value, out var normalized))
            throw new PathSafetyException($"'{value}' is not a safe relative path.");
        return normalized;
    }

    /// <summary>Joins a safe relative path below a root and proves the resolved child stays there.
    /// The root is created by the caller; this method only compares absolute paths.</summary>
    public static string CombineWithin(string root, string relative)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var normalized = Relative(relative);
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var child = Path.GetFullPath(Path.Combine(
            rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsWithin(rootFull, child))
            throw new PathSafetyException($"'{relative}' escapes '{root}'.");
        return child;
    }

    /// <summary>True when <paramref name="path"/> is the root itself or a descendant. Comparison
    /// follows the host's path case rules and resolves <c>.</c>/<c>..</c> first.</summary>
    public static bool IsWithin(string root, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var pathFull = Path.GetFullPath(path);
        if (string.Equals(rootFull, pathFull, Comparison))
            return true;
        var prefix = rootFull + Path.DirectorySeparatorChar;
        return pathFull.StartsWith(prefix, Comparison);
    }

    /// <summary>Validates one file name (not a path). It rejects separators, drive/stream colons,
    /// control characters, dot segments, surrounding whitespace and a caller's length limit.</summary>
    public static bool TryFileStem(
        string? value,
        int maxLength,
        out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            reason = "The name is empty.";
            return false;
        }
        if (value.Length > maxLength)
        {
            reason = $"The name is longer than {maxLength} characters.";
            return false;
        }
        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            reason = "The name has leading or trailing whitespace.";
            return false;
        }
        if (value is "." or "..")
        {
            reason = "The name is a dot segment.";
            return false;
        }
        foreach (var character in value)
        {
            if (character is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'
                || char.IsControl(character))
            {
                reason = $"The name contains the invalid character '{character}'.";
                return false;
            }
        }
        return true;
    }

    /// <summary>Validates a file stem or throws.</summary>
    public static string FileStem(string value, int maxLength)
    {
        if (!TryFileStem(value, maxLength, out var reason))
            throw new PathSafetyException(reason);
        return value;
    }

    private static bool IsSafeSegment(string segment)
    {
        if (segment.Length == 0 || segment == "." || segment == "..")
            return false;
        if (segment is [var first, ..] && first == '~')
            return false;
        foreach (var character in segment)
        {
            if (character is ':' or '\0' || char.IsControl(character))
                return false;
        }
        return true;
    }

    private static StringComparison Comparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
}

/// <summary>A path or name failed the kit's confinement grammar.</summary>
public sealed class PathSafetyException(string message) : Exception(message);
