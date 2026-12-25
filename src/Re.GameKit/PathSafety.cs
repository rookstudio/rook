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
        if (value.IndexOf('\\') < 0 && IsNormalizedRelative(value))
        {
            normalized = value;
            return true;
        }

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
            // A leading tilde on the first segment reads as a home-relative path; later segments
            // are literal names, such as a resource pack's "textures/~icons.png".
            if (kept.Count == 0 && segment[0] == '~')
                return false;
            if (!IsSafeSegment(segment.AsSpan()))
                return false;
            kept.Add(segment);
        }

        if (kept.Count == 0)
            return false;
        normalized = string.Join('/', kept);
        return true;
    }

    private static bool IsNormalizedRelative(string value)
    {
        if (value[0] is '/' or '~')
            return false;
        if (value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':')
            return false;
        var start = 0;
        for (var position = 0; position <= value.Length; position++)
        {
            if (position != value.Length && value[position] != '/')
                continue;
            if (position == start || !IsSafeSegment(value.AsSpan(start, position - start)))
                return false;
            start = position + 1;
        }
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
        if (value[^1] is ' ' or '.')
        {
            reason = "The name ends with a space or dot, which Windows strips.";
            return false;
        }
        if (IsReservedName(value.AsSpan()))
        {
            reason = "The name is a Windows reserved device name.";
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

    private static bool IsSafeSegment(ReadOnlySpan<char> segment)
    {
        if (segment.Length == 0)
            return false;
        // Windows strips trailing spaces and dots per component, so a lexical segment such as
        // ".. " would resolve to the parent even though it is not the exact ".." token. This also
        // rejects the exact "." and ".." tokens.
        if (segment[^1] is ' ' or '.')
            return false;
        if (IsReservedName(segment))
            return false;
        foreach (var character in segment)
        {
            if (character is ':' or '\0' || char.IsControl(character))
                return false;
        }
        return true;
    }

    private static bool IsReservedName(ReadOnlySpan<char> value)
    {
        var dot = value.IndexOf('.');
        var stem = dot < 0 ? value : value[..dot];
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("CLOCK$", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (stem.Length == 4
            && (stem[..3].Equals("COM", StringComparison.OrdinalIgnoreCase)
                || stem[..3].Equals("LPT", StringComparison.OrdinalIgnoreCase))
            && stem[3] is >= '1' and <= '9')
        {
            return true;
        }
        return false;
    }

    private static StringComparison Comparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
}

/// <summary>A path or name failed the kit's confinement grammar.</summary>
public sealed class PathSafetyException(string message) : Exception(message);
