using System.Globalization;

namespace Re.Modules;

/// <summary>A small semantic version used by the signed module index. Build metadata is ignored for
/// ordering; a prerelease sorts before the same release and compares identifier by identifier.</summary>
public readonly record struct ModuleVersion(
    int Major,
    int Minor,
    int Patch,
    string PreRelease) : IComparable<ModuleVersion>
{
    /// <summary>Parses <c>major.minor.patch[-prerelease]</c>; build metadata after <c>+</c> is
    /// accepted and ignored.</summary>
    public static bool TryParse(string? text, out ModuleVersion version, out string? error)
    {
        version = default;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "version is empty.";
            return false;
        }

        var value = text.Trim();
        var plus = value.IndexOf('+');
        if (plus >= 0)
            value = value[..plus];
        var dash = value.IndexOf('-');
        var release = dash < 0 ? value : value[..dash];
        var preRelease = dash < 0 ? string.Empty : value[(dash + 1)..];
        var parts = release.Split('.');
        if (parts.Length != 3
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch)
            || major < 0 || minor < 0 || patch < 0)
        {
            error = $"'{text}' is not a semantic version (expected major.minor.patch).";
            return false;
        }

        if (preRelease.Length > 0 && preRelease.Split('.').Any(part =>
                part.Length == 0
                || !part.All(character => char.IsAsciiLetterOrDigit(character) || character == '-')))
        {
            error = $"'{text}' has an invalid prerelease.";
            return false;
        }

        version = new ModuleVersion(major, minor, patch, preRelease);
        return true;
    }

    /// <inheritdoc />
    public int CompareTo(ModuleVersion other)
    {
        var release = Major.CompareTo(other.Major);
        if (release != 0)
            return release;
        release = Minor.CompareTo(other.Minor);
        if (release != 0)
            return release;
        release = Patch.CompareTo(other.Patch);
        if (release != 0)
            return release;
        if (PreRelease.Length == 0 && other.PreRelease.Length == 0)
            return 0;
        if (PreRelease.Length == 0)
            return 1;
        if (other.PreRelease.Length == 0)
            return -1;

        var left = PreRelease.Split('.');
        var right = other.PreRelease.Split('.');
        for (var index = 0; index < Math.Min(left.Length, right.Length); index++)
        {
            var numeric = int.TryParse(left[index], NumberStyles.None, CultureInfo.InvariantCulture, out var a);
            var otherNumeric = int.TryParse(right[index], NumberStyles.None, CultureInfo.InvariantCulture, out var b);
            var comparison = numeric && otherNumeric
                ? a.CompareTo(b)
                : numeric
                    ? -1
                    : otherNumeric
                        ? 1
                        : string.CompareOrdinal(left[index], right[index]);
            if (comparison != 0)
                return comparison;
        }

        return left.Length.CompareTo(right.Length);
    }

    /// <inheritdoc />
    public override string ToString() =>
        PreRelease.Length == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{Major}.{Minor}.{Patch}-{PreRelease}");
}

/// <summary>A small range grammar shared by index dependencies and schema-4 manifest
/// <c>requires</c>: exact versions, <c>*</c>, comma/space separated comparisons, caret and tilde.
/// It deliberately does not try to reimplement every NuGet interval syntax; the grammar is
/// documented in <c>docs/module-sdk.md</c>.</summary>
public sealed record ModuleVersionRange
{
    private readonly IReadOnlyList<Func<ModuleVersion, bool>> _tests;
    private readonly string _text;

    private ModuleVersionRange(string text, IReadOnlyList<Func<ModuleVersion, bool>> tests)
    {
        _text = text;
        _tests = tests;
    }

    /// <summary>Whether the range accepts <paramref name="version"/>.</summary>
    public bool Contains(ModuleVersion version) => _tests.All(test => test(version));

    /// <inheritdoc />
    public override string ToString() => _text;

    /// <summary>Parses a range; null/empty and <c>*</c> mean any version.</summary>
    public static bool TryParse(
        string? text,
        out ModuleVersionRange? range,
        out string? error)
    {
        range = null;
        error = null;
        var value = text?.Trim() ?? string.Empty;
        if (value.Length == 0 || value == "*")
        {
            range = new ModuleVersionRange("*", []);
            return true;
        }

        var tokens = value
            .Replace(",", " ", StringComparison.Ordinal)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var tests = new List<Func<ModuleVersion, bool>>();
        foreach (var token in tokens)
        {
            var operatorLength = 0;
            if (token.StartsWith(">=", StringComparison.Ordinal)
                || token.StartsWith("<=", StringComparison.Ordinal)
                || token.StartsWith("==", StringComparison.Ordinal))
            {
                operatorLength = 2;
            }
            else if (token.Length > 0 && token[0] is '>' or '<' or '=' or '^' or '~')
            {
                operatorLength = 1;
            }

            var op = operatorLength == 0 ? "=" : token[..operatorLength];
            var versionText = token[operatorLength..];
            if (!ModuleVersion.TryParse(versionText, out var target, out var versionError))
            {
                error = $"range '{text}' is invalid: {versionError}";
                return false;
            }

            switch (op)
            {
                case "=" or "==":
                    tests.Add(candidate => candidate.CompareTo(target) == 0);
                    break;
                case ">":
                    tests.Add(candidate => candidate.CompareTo(target) > 0);
                    break;
                case ">=":
                    tests.Add(candidate => candidate.CompareTo(target) >= 0);
                    break;
                case "<":
                    tests.Add(candidate => candidate.CompareTo(target) < 0);
                    break;
                case "<=":
                    tests.Add(candidate => candidate.CompareTo(target) <= 0);
                    break;
                case "^":
                    tests.Add(candidate => candidate.CompareTo(target) >= 0
                        && candidate.Major == target.Major);
                    break;
                case "~":
                    tests.Add(candidate => candidate.CompareTo(target) >= 0
                        && candidate.Major == target.Major
                        && candidate.Minor == target.Minor);
                    break;
                default:
                    error = $"range '{text}' uses unsupported operator '{op}'.";
                    return false;
            }
        }

        range = new ModuleVersionRange(value, tests);
        return true;
    }
}
