using System.Collections.ObjectModel;
using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Coverage state for one target locale relative to a source catalog.</summary>
/// <param name="Locale">The normalized target locale.</param>
/// <param name="IsRequired">True when the locale is required by policy (or when no explicit
/// required list was supplied and the locale came from the provided overlays).</param>
/// <param name="Exists">True when an overlay catalog was supplied for the locale.</param>
/// <param name="IsFresh">True when the overlay's source hash matches the current source catalog
/// and its locale relation is valid; stale overlays never cover keys.</param>
/// <param name="SourceKeyCount">Number of keys in the source catalog.</param>
/// <param name="CoveredKeyCount">Number of source keys validly covered by a fresh overlay.</param>
/// <param name="MissingKeys">Source keys not covered, sorted ordinal.</param>
/// <param name="Diagnostics">Findings for this locale, bounded by the toolchain limits.</param>
public sealed record LocaleCoverage(
    string Locale,
    bool IsRequired,
    bool Exists,
    bool IsFresh,
    int SourceKeyCount,
    int CoveredKeyCount,
    IReadOnlyList<string> MissingKeys,
    IReadOnlyList<ToolchainDiagnostic> Diagnostics)
{
    /// <summary>True when a fresh valid overlay covers every source key without diagnostics.</summary>
    public bool IsComplete =>
        Exists && IsFresh && MissingKeys.Count == 0 && Diagnostics.Count == 0;
}

/// <summary>Deterministic coverage report over a source catalog and zero or more target-locale
/// overlays.</summary>
/// <param name="SourceLocale">The normalized source catalog locale.</param>
/// <param name="SourceHash">The source catalog content hash.</param>
/// <param name="RequiredLocales">Normalized required locales in ordinal order.</param>
/// <param name="Locales">Locale coverage entries ordered by locale ordinal.</param>
/// <param name="Diagnostics">Report-level findings, bounded by the toolchain limits.</param>
public sealed record CoverageReport(
    string SourceLocale,
    string SourceHash,
    IReadOnlyList<string> RequiredLocales,
    IReadOnlyList<LocaleCoverage> Locales,
    IReadOnlyList<ToolchainDiagnostic> Diagnostics)
{
    /// <summary>True when the report has no findings and every required locale is complete and
    /// every supplied optional overlay is complete.</summary>
    public bool IsComplete =>
        Diagnostics.Count == 0
        && Locales.All(locale => locale.IsComplete || (!locale.IsRequired && !locale.Exists));
}

/// <summary>Checks target-locale key coverage and overlay validity against a source catalog.
/// Overlays with a stale source hash, missing provenance or any structural/CLDR finding never
/// cover keys; missing required locales produce a <see cref="LocaleCoverage"/> with no coverage.
/// Overlays may be partial here so gaps are reported rather than rejected; use
/// <see cref="ToolchainValidator.ValidateOverlay"/> for strict publish validation.</summary>
public static class CoverageChecker
{
    /// <summary>Builds a coverage report. When <paramref name="requiredLocales"/> is null the
    /// distinct supplied overlay locales are treated as required. The source locale itself is
    /// always covered by the source catalog and is ignored if named as required. The combined
    /// distinct required and overlay locale set is bounded by
    /// <see cref="ToolchainLimits.MaxLocales"/>; the required input is enumerated with an early
    /// cap so oversized or infinite sequences cannot be materialized.</summary>
    public static CoverageReport Check(
        LocalizationCatalog source,
        IEnumerable<LocalizationCatalog> overlays,
        IEnumerable<string>? requiredLocales = null,
        ToolchainLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(overlays);
        var effective = limits ?? ToolchainLimits.Default;
        var maxDiagnostics = effective.EffectiveMaxDiagnostics;
        var maxLocales = effective.EffectiveMaxLocales;
        var top = new DiagnosticBag(maxDiagnostics);

        ToolchainValidator.ValidateSourceCatalogCore(source, effective, top);
        if (top.HasDiagnostics)
        {
            return new CoverageReport(
                source.Locale,
                source.ContentHash,
                [],
                [],
                top.ToList());
        }

        var required = new SortedSet<string>(StringComparer.Ordinal);
        var localeLimitReported = false;
        void ReportLocaleLimit(string message)
        {
            if (localeLimitReported)
            {
                return;
            }

            localeLimitReported = true;
            top.Add(ToolchainDiagnosticCode.LimitExceeded, message);
        }

        if (requiredLocales is not null)
        {
            using var enumerator = requiredLocales.GetEnumerator();
            var scanned = 0;
            while (scanned < maxLocales && enumerator.MoveNext())
            {
                scanned++;
                var raw = enumerator.Current;
                if (!LocalizationLocale.TryNormalize(raw, out var normalized))
                {
                    top.Add(
                        ToolchainDiagnosticCode.InvalidLocale,
                        $"Required locale '{raw}' is not a valid locale tag.",
                        locale: raw);
                    continue;
                }

                if (!string.Equals(normalized, source.Locale, StringComparison.Ordinal))
                {
                    required.Add(normalized);
                }
            }

            if (scanned == maxLocales && enumerator.MoveNext())
            {
                ReportLocaleLimit(
                    $"Required locale input exceeds the configured limit of {maxLocales} entries.");
            }
        }

        var overlayByLocale = new Dictionary<string, LocalizationCatalog>(StringComparer.Ordinal);
        var duplicateLocales = new HashSet<string>(StringComparer.Ordinal);
        var overlayCount = 0;
        var maxOverlayScan = (long)maxLocales * 2;
        foreach (var overlay in overlays)
        {
            overlayCount++;
            if (overlayCount > maxOverlayScan)
            {
                ReportLocaleLimit(
                    $"Overlay count exceeds the configured locale limit of {maxLocales}.");
                break;
            }

            if (overlay is null)
            {
                top.Add(
                    ToolchainDiagnosticCode.InvalidCatalog,
                    "Overlay collection must not contain null entries.");
                continue;
            }

            var locale = overlay.Locale;
            if (overlayByLocale.ContainsKey(locale))
            {
                duplicateLocales.Add(locale);
                top.Add(
                    ToolchainDiagnosticCode.DuplicateLocale,
                    $"More than one overlay was supplied for locale '{locale}'.",
                    locale: locale);
                continue;
            }

            var isRequired = required.Contains(locale);
            var combinedDistinct = required.Count + CountOptionalOverlays(overlayByLocale.Keys, required);
            if (!isRequired && combinedDistinct >= maxLocales)
            {
                ReportLocaleLimit(
                    $"Distinct required and overlay locales exceed the configured limit of {maxLocales}.");
                continue;
            }

            overlayByLocale.Add(locale, overlay);
        }

        if (requiredLocales is null)
        {
            foreach (var locale in overlayByLocale.Keys)
            {
                if (!string.Equals(locale, source.Locale, StringComparison.Ordinal))
                {
                    required.Add(locale);
                }
            }
        }

        var allLocales = new SortedSet<string>(required, StringComparer.Ordinal);
        foreach (var locale in overlayByLocale.Keys)
        {
            allLocales.Add(locale);
        }

        var localeReports = new List<LocaleCoverage>();
        foreach (var locale in allLocales)
        {
            var isRequired = required.Contains(locale);
            var hasOverlay = overlayByLocale.TryGetValue(locale, out var overlay);
            if (!hasOverlay)
            {
                var missing = new DiagnosticBag(maxDiagnostics);
                missing.Add(
                    ToolchainDiagnosticCode.MissingLocale,
                    $"Required locale '{locale}' has no overlay.",
                    locale: locale);
                localeReports.Add(new LocaleCoverage(
                    locale,
                    isRequired,
                    Exists: false,
                    IsFresh: false,
                    source.Messages.Count,
                    0,
                    new ReadOnlyCollection<string>(source.Messages.Keys.Order(StringComparer.Ordinal).ToArray()),
                    missing.ToList()));
                continue;
            }

            var diagnostics = new DiagnosticBag(maxDiagnostics);
            if (duplicateLocales.Contains(locale))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.DuplicateLocale,
                    $"More than one overlay was supplied for locale '{locale}'.",
                    locale: locale);
                localeReports.Add(new LocaleCoverage(
                    locale,
                    isRequired,
                    Exists: true,
                    IsFresh: false,
                    source.Messages.Count,
                    0,
                    new ReadOnlyCollection<string>(source.Messages.Keys.Order(StringComparer.Ordinal).ToArray()),
                    diagnostics.ToList()));
                continue;
            }

            if (string.Equals(overlay!.Locale, source.Locale, StringComparison.Ordinal))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidOverlay,
                    $"Overlay locale '{overlay.Locale}' must differ from source locale '{source.Locale}'.",
                    locale: overlay.Locale);
            }

            ToolchainValidator.ValidateOverlayCore(
                source,
                overlay,
                effective,
                diagnostics,
                allowSubset: true,
                includeKeySet: true,
                allowTestOnly: false);

            var isFresh = !string.Equals(overlay.Locale, source.Locale, StringComparison.Ordinal)
                && string.Equals(overlay.SourceLocale, source.Locale, StringComparison.Ordinal)
                && overlay.Provenance is not null
                && string.Equals(overlay.Provenance.SourceHash, source.ContentHash, StringComparison.Ordinal);

            var invalidKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var diagnostic in diagnostics.ToList())
            {
                if (diagnostic.Key is not null && source.Messages.ContainsKey(diagnostic.Key))
                {
                    invalidKeys.Add(diagnostic.Key);
                }
            }

            var covered = 0;
            var missingKeys = new List<string>();
            foreach (var key in source.Messages.Keys.Order(StringComparer.Ordinal))
            {
                if (isFresh && overlay.Messages.ContainsKey(key) && !invalidKeys.Contains(key))
                {
                    covered++;
                }
                else
                {
                    missingKeys.Add(key);
                }
            }

            localeReports.Add(new LocaleCoverage(
                locale,
                isRequired,
                Exists: true,
                IsFresh: isFresh,
                source.Messages.Count,
                covered,
                new ReadOnlyCollection<string>(missingKeys.ToArray()),
                diagnostics.ToList()));
        }

        return new CoverageReport(
            source.Locale,
            source.ContentHash,
            new ReadOnlyCollection<string>(required.ToArray()),
            new ReadOnlyCollection<LocaleCoverage>(localeReports.ToArray()),
            top.ToList());
    }

    private static int CountOptionalOverlays(
        IEnumerable<string> overlayLocales,
        IReadOnlySet<string> required)
    {
        var count = 0;
        foreach (var locale in overlayLocales)
        {
            if (!required.Contains(locale))
            {
                count++;
            }
        }

        return count;
    }
}
