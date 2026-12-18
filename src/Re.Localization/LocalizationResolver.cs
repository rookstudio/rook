using System.Globalization;

namespace Re.Localization;

/// <summary>Deterministic locale fallback resolver over validated catalogs. For each preferred
/// locale it tries the exact normalized tag and then progressively shorter parent tags
/// (<c>lang-region</c> -> <c>lang</c>), then the source locale chain, looking up the key per
/// catalog so subset translations fall back per key. Rendering uses the selected catalog's
/// locale for cardinal/ordinal plural category selection and message base direction, and, when
/// no culture is supplied, for number, date, time and list formatting; unknown platform locale
/// tags fall back to parent cultures or invariant formatting. Plural rules follow the CLDR
/// support policy documented on <see cref="MessageFormatter"/>, with unsupported languages
/// selecting <c>other</c> and reporting a diagnostic. Interpolated argument text is bidi
/// protected against the selected catalog locale's base direction as documented on
/// <see cref="MessageFormatter"/>. Resolution never throws for missing keys or arguments.</summary>
public sealed class LocalizationResolver : ILocalizationProvider
{
    private readonly Dictionary<string, LocalizationCatalog> _catalogsByLocale;
    private readonly Dictionary<string, CultureInfo> _culturesByLocale;
    private readonly List<string> _candidates;
    private readonly IReadOnlyList<string> _preferredLocales;
    private readonly IReadOnlyList<LocalizationCatalog> _catalogs;

    /// <summary>Creates a resolver over the supplied catalogs and preferred locales. All catalogs
    /// must share one source locale and have distinct locales; preferred locale tags must be
    /// valid. Runtime lookups never throw.</summary>
    /// <param name="catalogs">Catalogs including the canonical source catalog.</param>
    /// <param name="preferredLocales">Preferred locale tags in priority order; defaults to the
    /// source locale when null or empty.</param>
    /// <exception cref="ArgumentException">Catalogs are empty, have duplicate locales or
    /// inconsistent source locales, or a preferred locale tag is invalid.</exception>
    public LocalizationResolver(
        IEnumerable<LocalizationCatalog> catalogs,
        IEnumerable<string>? preferredLocales = null)
    {
        ArgumentNullException.ThrowIfNull(catalogs);

        var catalogList = new List<LocalizationCatalog>();
        foreach (var catalog in catalogs)
        {
            if (catalog is null)
            {
                throw new ArgumentException("Catalogs must not contain null entries.", nameof(catalogs));
            }

            catalogList.Add(catalog);
        }

        if (catalogList.Count == 0)
        {
            throw new ArgumentException("At least one catalog is required.", nameof(catalogs));
        }

        var sourceLocale = catalogList[0].SourceLocale;
        var catalogsByLocale = new Dictionary<string, LocalizationCatalog>(StringComparer.Ordinal);
        var culturesByLocale = new Dictionary<string, CultureInfo>(StringComparer.Ordinal);
        foreach (var catalog in catalogList)
        {
            if (!string.Equals(catalog.SourceLocale, sourceLocale, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Catalog '{catalog.Locale}' has sourceLocale '{catalog.SourceLocale}', expected '{sourceLocale}'.",
                    nameof(catalogs));
            }

            if (!catalogsByLocale.TryAdd(catalog.Locale, catalog))
            {
                throw new ArgumentException(
                    $"Duplicate catalog for locale '{catalog.Locale}'.",
                    nameof(catalogs));
            }

            culturesByLocale.Add(catalog.Locale, ResolveCulture(catalog.Locale));
        }

        var preferred = new List<string>();
        var seenPreferred = new HashSet<string>(StringComparer.Ordinal);
        if (preferredLocales is not null)
        {
            foreach (var rawLocale in preferredLocales)
            {
                if (!LocalizationLocale.TryNormalize(rawLocale, out var normalized))
                {
                    throw new ArgumentException(
                        $"Preferred locale '{rawLocale}' is not a valid locale tag.",
                        nameof(preferredLocales));
                }

                if (seenPreferred.Add(normalized))
                {
                    preferred.Add(normalized);
                }
            }
        }

        if (preferred.Count == 0)
        {
            preferred.Add(sourceLocale);
        }

        var candidates = new List<string>();
        var seenCandidates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var preferredLocale in preferred)
        {
            AddFallbackChain(preferredLocale);
        }

        AddFallbackChain(sourceLocale);

        _catalogsByLocale = catalogsByLocale;
        _culturesByLocale = culturesByLocale;
        _candidates = candidates;
        _preferredLocales = Array.AsReadOnly(preferred.ToArray());
        _catalogs = Array.AsReadOnly(catalogList.OrderBy(catalog => catalog.Locale, StringComparer.Ordinal).ToArray());

        void AddFallbackChain(string normalizedTag)
        {
            foreach (var candidate in LocalizationLocale.GetFallbackChain(normalizedTag))
            {
                if (seenCandidates.Add(candidate))
                {
                    candidates.Add(candidate);
                }
            }
        }
    }

    /// <summary>The shared source locale of all catalogs.</summary>
    public string SourceLocale => _catalogs[0].SourceLocale;

    /// <summary>Normalized preferred locales in priority order.</summary>
    public IReadOnlyList<string> PreferredLocales => _preferredLocales;

    /// <summary>The catalogs this resolver can select from, ordered by locale.</summary>
    public IReadOnlyList<LocalizationCatalog> Catalogs => _catalogs;

    /// <inheritdoc />
    public LocalizedText Resolve(
        string key,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CultureInfo? culture = null)
    {
        var requestedLocale = _preferredLocales[0];
        if (string.IsNullOrEmpty(key))
        {
            return new LocalizedText(
                key ?? string.Empty,
                null,
                requestedLocale,
                IsFallback: false,
                [
                    new LocalizationDiagnostic(
                        LocalizationDiagnosticCode.MissingKey,
                        "Localization key must not be empty.",
                        Key: key,
                        Locale: requestedLocale),
                ]);
        }

        LocalizationCatalog? selectedCatalog = null;
        MessageTemplate? selectedTemplate = null;
        foreach (var candidate in _candidates)
        {
            if (!_catalogsByLocale.TryGetValue(candidate, out var catalog))
            {
                continue;
            }

            if (catalog.TryGetTemplate(key, out var template))
            {
                selectedCatalog = catalog;
                selectedTemplate = template;
                break;
            }
        }

        if (selectedCatalog is null || selectedTemplate is null)
        {
            return new LocalizedText(
                key,
                null,
                requestedLocale,
                IsFallback: false,
                [
                    new LocalizationDiagnostic(
                        LocalizationDiagnosticCode.MissingKey,
                        $"Key '{key}' was not found in any catalog for locale '{requestedLocale}'.",
                        Key: key,
                        Locale: requestedLocale),
                ]);
        }

        var isFallback = !string.Equals(selectedCatalog.Locale, requestedLocale, StringComparison.Ordinal);
        var diagnostics = new List<LocalizationDiagnostic>();
        if (isFallback)
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.FallbackUsed,
                $"Key '{key}' resolved from fallback locale '{selectedCatalog.Locale}' instead of '{requestedLocale}'.",
                Key: key,
                Locale: selectedCatalog.Locale));
        }

        var rendered = MessageRenderer.Render(
            selectedTemplate,
            arguments,
            culture ?? _culturesByLocale[selectedCatalog.Locale],
            selectedCatalog.Locale);
        if (rendered.Diagnostics.Count > 0)
        {
            foreach (var diagnostic in rendered.Diagnostics)
            {
                diagnostics.Add(diagnostic with { Key = key });
            }
        }

        return new LocalizedText(
            key,
            rendered.Text,
            selectedCatalog.Locale,
            isFallback,
            diagnostics);
    }

    private static CultureInfo ResolveCulture(string locale)
    {
        foreach (var candidate in LocalizationLocale.GetFallbackChain(locale))
        {
            try
            {
                return CultureInfo.GetCultureInfo(candidate);
            }
            catch (CultureNotFoundException)
            {
            }
            catch (ArgumentException)
            {
            }
        }

        return CultureInfo.InvariantCulture;
    }
}
