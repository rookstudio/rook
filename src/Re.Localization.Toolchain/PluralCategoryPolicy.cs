using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Reports the CLDR 49.0.0 cardinal and ordinal plural categories a locale can select.
/// Matching uses the same deterministic parent-tag fallback as Re.Localization
/// (<c>pt-PT</c> matches its exact rule when present, <c>pt-BR</c> falls back to <c>pt</c>,
/// <c>zh-Hant-TW</c> to a bundled parent). Locales absent from the bundled data, including
/// cardinal locales without an ordinal rule when asking for ordinals, return <c>false</c> so
/// validation can fail closed instead of guessing categories.</summary>
public static class PluralCategoryPolicy
{
    private static readonly string[] CategoryOrder = ["zero", "one", "two", "few", "many", "other"];
    private static readonly Dictionary<string, RequiredCategories> CardinalRows = BuildCardinal();
    private static readonly Dictionary<string, RequiredCategories> OrdinalRows = BuildOrdinal();

    /// <summary>The bundled CLDR plural release these requirements were generated from.</summary>
    public const string CldrVersion = PluralCategoryData.CldrVersion;

    /// <summary>Tries to get the categories a locale selects for cardinal or ordinal plural
    /// expressions. The returned list is ordered <c>zero, one, two, few, many, other</c> and always
    /// includes <c>other</c>.</summary>
    public static bool TryGetRequiredCategories(
        string? locale,
        bool ordinal,
        [NotNullWhen(true)] out IReadOnlyList<string>? categories)
    {
        categories = null;
        if (string.IsNullOrEmpty(locale))
        {
            return false;
        }

        var rows = ordinal ? OrdinalRows : CardinalRows;
        foreach (var candidate in Candidates(locale))
        {
            if (rows.TryGetValue(candidate, out var row))
            {
                categories = ordinal ? row.Ordinal : row.Cardinal;
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> Candidates(string locale)
    {
        var current = locale.Replace('_', '-').ToLowerInvariant();
        while (current.Length > 0)
        {
            yield return current;
            var separator = current.LastIndexOf('-');
            if (separator <= 0)
            {
                yield break;
            }

            current = current[..separator];
        }
    }

    private static Dictionary<string, RequiredCategories> BuildCardinal()
    {
        var rows = new Dictionary<string, RequiredCategories>(StringComparer.Ordinal);
        foreach (var row in PluralCategoryData.Rows)
        {
            rows.Add(row.Locale, new RequiredCategories(Parse(row.Cardinal), Parse(row.Ordinal)));
        }

        return rows;
    }

    private static Dictionary<string, RequiredCategories> BuildOrdinal()
    {
        var rows = new Dictionary<string, RequiredCategories>(StringComparer.Ordinal);
        foreach (var locale in OrdinalCategoryData.Locales)
        {
            var row = PluralCategoryData.Rows.First(entry => entry.Locale == locale);
            rows.Add(locale, new RequiredCategories(Parse(row.Cardinal), Parse(row.Ordinal)));
        }

        return rows;
    }

    private static IReadOnlyList<string> Parse(string categories)
    {
        var values = categories.Split(',');
        Array.Sort(values, (left, right) =>
            Array.IndexOf(CategoryOrder, left).CompareTo(Array.IndexOf(CategoryOrder, right)));
        return new ReadOnlyCollection<string>(values);
    }

    private sealed record RequiredCategories(IReadOnlyList<string> Cardinal, IReadOnlyList<string> Ordinal);
}
