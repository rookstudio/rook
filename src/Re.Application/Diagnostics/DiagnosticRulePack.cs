using System.Globalization;

namespace Re.Application.Diagnostics;

/// <summary>Closed schema limits and literals for diagnostics rule-pack documents.</summary>
internal static class DiagnosticRulePackConstants
{
    internal const int SchemaVersion = 1;
    internal const string Kind = "diagnostics-rule-pack";
    internal const int MaxDocumentBytes = 256 * 1024;
    internal const int MaxIdLength = 64;
    internal const int MaxVersionLength = 64;
    internal const int MaxDisplayNameLength = 120;
    internal const int MaxRules = 64;
    internal const int MaxGameIds = 8;
    internal const int MaxRedactTokens = 32;
    internal const int MinRedactLength = 4;
    internal const int MaxRedactLength = 64;
    internal const int MaxClauses = 8;
    internal const int MaxAtoms = 4;
    internal const int MaxLiteralLength = 64;
    internal const int MaxTitleLength = 160;
    internal const int MaxDetailLength = 600;
    internal const int MaxFilterValues = 8;
    internal const int MaxEmittedCodeLength = 128;
}

/// <summary>One validated diagnostics rule pack. Every field is bounded and data-only; the host
/// owns matching, filtering, redaction and evidence.</summary>
internal sealed record DiagnosticRulePack(
    string Id,
    string Version,
    string DisplayName,
    string Namespace,
    IReadOnlyList<string> GameIds,
    IReadOnlyList<string> Redact,
    IReadOnlyList<DiagnosticRule> Rules);

/// <summary>One validated rule. <see cref="Code"/> is the emitted stable id
/// (<c>namespace + "." + rule.id</c>).</summary>
internal sealed record DiagnosticRule(
    string Id,
    string Code,
    string Severity,
    string Title,
    string Detail,
    double Confidence,
    DiagnosticRuleFilters? Filters,
    IReadOnlyList<DiagnosticRuleClause> Match,
    DiagnosticRuleNext? Next)
{
    internal const string SeverityError = "error";
    internal const string SeverityWarning = "warning";
    internal const string SeverityInfo = "info";

    internal string TitleKey => $"diagnostics.{Code}.title";

    internal string DetailKey => $"diagnostics.{Code}.detail";
}

internal sealed record DiagnosticRuleFilters(
    IReadOnlyList<string>? Loaders,
    IReadOnlyList<string>? Sides,
    IReadOnlyList<string>? Os,
    IReadOnlyList<string>? Arch,
    IReadOnlyList<string>? GameVersions,
    IReadOnlyList<string>? SourceKinds,
    IReadOnlyList<string>? Levels);

internal sealed record DiagnosticRuleClause(IReadOnlyList<DiagnosticRuleAtom> All);

internal sealed record DiagnosticRuleAtom(string Literal, bool IgnoreCase = false);

/// <summary>Closed host-built continuation action. It never carries paths, subjects, argv or
/// free-form commands.</summary>
internal sealed record DiagnosticRuleNext(string Kind, string? SourceKind = null)
{
    internal const string RerunDiagnostics = "rerun-diagnostics";
    internal const string ViewSource = "view-source";
    internal const string OpenInstance = "open-instance";
    internal const string InspectJava = "inspect-java";
    internal const string InspectContent = "inspect-content";
    internal const string InspectSaves = "inspect-saves";
    internal const string InspectVerify = "inspect-verify";

    internal static readonly IReadOnlySet<string> Kinds = new HashSet<string>(
        StringComparer.Ordinal)
    {
        RerunDiagnostics,
        ViewSource,
        OpenInstance,
        InspectJava,
        InspectContent,
        InspectSaves,
        InspectVerify,
    };
}

/// <summary>Small semver reader for rules-pack versions and ordering. Matches
/// <c>major.minor.patch[-prerelease]</c>; no build metadata is accepted in the closed schema.</summary>
internal readonly record struct DiagnosticVersion(
    int Major,
    int Minor,
    int Patch,
    string PreRelease) : IComparable<DiagnosticVersion>
{
    internal static bool TryParse(string? text, out DiagnosticVersion version)
    {
        version = default;
        if (string.IsNullOrEmpty(text) || text.Length > DiagnosticRulePackConstants.MaxVersionLength)
            return false;
        var dash = text.IndexOf('-');
        var release = dash < 0 ? text : text[..dash];
        var preRelease = dash < 0 ? string.Empty : text[(dash + 1)..];
        var parts = release.Split('.');
        if (parts.Length != 3
            || !TryParsePart(parts[0], out var major)
            || !TryParsePart(parts[1], out var minor)
            || !TryParsePart(parts[2], out var patch))
        {
            return false;
        }
        if (dash >= 0)
        {
            if (preRelease.Length == 0)
                return false;
            foreach (var part in preRelease.Split('.'))
            {
                if (part.Length == 0
                    || !part.All(character => char.IsAsciiLetterOrDigit(character) || character == '-'))
                {
                    return false;
                }
            }
        }
        version = new DiagnosticVersion(major, minor, patch, preRelease);
        return true;
    }

    internal static bool IsWellFormed(string? text) => TryParse(text, out _);

    public int CompareTo(DiagnosticVersion other)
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
            var leftNumeric = int.TryParse(
                left[index], NumberStyles.None, CultureInfo.InvariantCulture, out var a);
            var rightNumeric = int.TryParse(
                right[index], NumberStyles.None, CultureInfo.InvariantCulture, out var b);
            var comparison = leftNumeric && rightNumeric
                ? a.CompareTo(b)
                : leftNumeric
                    ? -1
                    : rightNumeric
                        ? 1
                        : StringComparer.Ordinal.Compare(left[index], right[index]);
            if (comparison != 0)
                return comparison;
        }
        return left.Length.CompareTo(right.Length);
    }

    public override string ToString() =>
        PreRelease.Length == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{Major}.{Minor}.{Patch}-{PreRelease}");

    private static bool TryParsePart(string part, out int value) =>
        int.TryParse(
            part,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out value)
        && value >= 0
        && (part.Length == 1 || part[0] != '0');
}

/// <summary>Closed tokens accepted by the rule-pack schema.</summary>
internal static class DiagnosticRulePackVocabulary
{
    internal static readonly IReadOnlySet<string> Sides = new HashSet<string>(
        StringComparer.Ordinal) { "client", "server" };

    internal static readonly IReadOnlySet<string> Os = new HashSet<string>(
        StringComparer.Ordinal)
    {
        "linux", "windows", "macos", "freebsd", "android", "ios",
    };

    internal static readonly IReadOnlySet<string> Arch = new HashSet<string>(
        StringComparer.Ordinal) { "x64", "arm64", "x86", "arm" };

    internal static readonly IReadOnlySet<string> SourceKinds = new HashSet<string>(
        StringComparer.Ordinal)
    {
        "session-log", "game-log", "crash-report", "system", "session-output",
    };

    internal static readonly IReadOnlySet<string> Levels = new HashSet<string>(
        StringComparer.Ordinal) { "trace", "debug", "info", "warn", "error", "fatal" };

    internal static readonly IReadOnlySet<string> Severities = new HashSet<string>(
        StringComparer.Ordinal)
    {
        DiagnosticRule.SeverityError, DiagnosticRule.SeverityWarning, DiagnosticRule.SeverityInfo,
    };

    internal static bool IsLoaderToken(string? value) =>
        value is { Length: > 0 and <= 32 }
        && (char.IsAsciiLetterLower(value[0]) || char.IsAsciiDigit(value[0]))
        && value.All(character => char.IsAsciiLetterLower(character)
            || char.IsAsciiDigit(character)
            || character is '.' or '_' or '-');

    internal static bool IsRuleId(string? value) =>
        value is { Length: > 0 and <= 64 }
        && (char.IsAsciiLetterLower(value[0]) || char.IsAsciiDigit(value[0]))
        && value.All(character => char.IsAsciiLetterLower(character)
            || char.IsAsciiDigit(character)
            || character is '.' or '-');

    internal static bool IsGameVersionToken(string? value)
    {
        if (value is not { Length: > 0 and <= 33 })
            return false;
        var wildcard = value.EndsWith('*');
        var body = wildcard ? value[..^1] : value;
        if (body.Length is < 1 or > 32
            || !char.IsAsciiLetterOrDigit(body[0])
            || body.Any(character => character == '*'))
        {
            return false;
        }
        return body.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or '+' or '-');
    }

    internal static bool IsEcosystemId(string? value)
    {
        if (value is null || value.Length > 68
            || !value.StartsWith("eco:", StringComparison.Ordinal))
        {
            return false;
        }
        var shortId = value[4..];
        return shortId.Length is > 0 and <= 64
            && char.IsAsciiLetterOrDigit(shortId[0])
            && shortId.All(character => char.IsAsciiLetterLower(character)
                || char.IsAsciiDigit(character)
                || character is '.' or '_' or '-');
    }
}
