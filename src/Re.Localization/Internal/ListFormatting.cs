using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Re.Localization;

/// <summary>Vendored CLDR list pattern row for a locale: standard (conjunction) and or
/// (disjunction) patterns with start, middle, end and two-item variants.</summary>
internal readonly struct CldrListPatternData(
    string locale,
    string standardStart,
    string standardMiddle,
    string standardEnd,
    string standardTwo,
    string orStart,
    string orMiddle,
    string orEnd,
    string orTwo)
{
    internal string Locale { get; } = locale;

    internal string StandardStart { get; } = standardStart;

    internal string StandardMiddle { get; } = standardMiddle;

    internal string StandardEnd { get; } = standardEnd;

    internal string StandardTwo { get; } = standardTwo;

    internal string OrStart { get; } = orStart;

    internal string OrMiddle { get; } = orMiddle;

    internal string OrEnd { get; } = orEnd;

    internal string OrTwo { get; } = orTwo;
}

internal sealed class ListPatterns(
    string start,
    string middle,
    string end,
    string two)
{
    internal string Start { get; } = start;

    internal string Middle { get; } = middle;

    internal string End { get; } = end;

    internal string Two { get; } = two;
}

/// <summary>Formats lists with CLDR 49.0.0 patterns for conjunction and disjunction styles.
/// Locale lookup uses deterministic parent-tag fallback; unsupported locales report failure so
/// the renderer can fall back to a separator-only pattern and a diagnostic.</summary>
internal static class ListFormatting
{
    private static readonly Dictionary<string, (ListPatterns Conjunction, ListPatterns Disjunction)> Patterns =
        Build(ListPatternData.Locales);

    internal static bool TryGetPatterns(
        string? localeTag,
        bool disjunction,
        [NotNullWhen(true)] out ListPatterns? patterns)
    {
        foreach (var candidate in CldrLocaleTag.GetCandidates(localeTag))
        {
            if (Patterns.TryGetValue(candidate, out var entry))
            {
                patterns = disjunction ? entry.Disjunction : entry.Conjunction;
                return true;
            }
        }

        patterns = null;
        return false;
    }

    internal static ListPatterns CreateSeparatorFallback(string? listSeparator)
    {
        var separator = string.IsNullOrEmpty(listSeparator) ? ", " : listSeparator;
        var pattern = "{0}" + separator + "{1}";
        return new ListPatterns(pattern, pattern, pattern, pattern);
    }

    internal static string Format(IReadOnlyList<string> items, ListPatterns patterns)
    {
        return items.Count switch
        {
            0 => string.Empty,
            1 => items[0],
            2 => Apply(patterns.Two, items[0], items[1]),
            _ => FormatMany(items, patterns),
        };
    }

    private static string FormatMany(IReadOnlyList<string> items, ListPatterns patterns)
    {
        var result = Apply(patterns.Start, items[0], items[1]);
        for (var index = 2; index < items.Count - 1; index++)
        {
            result = Apply(patterns.Middle, result, items[index]);
        }

        return Apply(patterns.End, result, items[^1]);
    }

    private static string Apply(string pattern, string first, string second)
    {
        var builder = new StringBuilder(pattern.Length + first.Length + second.Length);
        var index = 0;
        while (index < pattern.Length)
        {
            if (pattern[index] == '{'
                && index + 2 < pattern.Length
                && pattern[index + 1] is '0' or '1'
                && pattern[index + 2] == '}')
            {
                builder.Append(pattern[index + 1] == '0' ? first : second);
                index += 3;
                continue;
            }

            builder.Append(pattern[index]);
            index++;
        }

        return builder.ToString();
    }

    private static Dictionary<string, (ListPatterns Conjunction, ListPatterns Disjunction)> Build(
        CldrListPatternData[] data)
    {
        var result = new Dictionary<string, (ListPatterns, ListPatterns)>(data.Length, StringComparer.Ordinal);
        foreach (var entry in data)
        {
            result.Add(
                entry.Locale,
                (
                    new ListPatterns(
                        entry.StandardStart,
                        entry.StandardMiddle,
                        entry.StandardEnd,
                        entry.StandardTwo),
                    new ListPatterns(entry.OrStart, entry.OrMiddle, entry.OrEnd, entry.OrTwo)
                ));
        }

        return result;
    }
}
