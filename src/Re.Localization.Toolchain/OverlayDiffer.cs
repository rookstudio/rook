using System.Collections.ObjectModel;
using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>One key-level change between two overlay catalogs.</summary>
/// <param name="Key">The message key.</param>
/// <param name="PreviousMessage">The message in the previous overlay, or <c>null</c> when added.</param>
/// <param name="CurrentMessage">The message in the current overlay, or <c>null</c> when removed.</param>
public sealed record OverlayKeyChange(string Key, string? PreviousMessage, string? CurrentMessage);

/// <summary>Comparison of a translation overlay against its canonical source catalog: key
/// coverage gaps, extra keys, untranslated entries and every validation finding (freshness,
/// provenance, structure, CLDR categories).</summary>
/// <param name="SourceLocale">The source catalog locale.</param>
/// <param name="Locale">The overlay catalog locale.</param>
/// <param name="SourceHash">The current source catalog content hash.</param>
/// <param name="OverlaySourceHash">The source hash declared by the overlay provenance, if any.</param>
/// <param name="IsFresh">True when the overlay is for a different locale and its declared source
/// hash equals the current source catalog content hash.</param>
/// <param name="MissingKeys">Source keys absent from the overlay, sorted ordinal.</param>
/// <param name="ExtraKeys">Overlay keys absent from the source, sorted ordinal.</param>
/// <param name="UntranslatedKeys">Shared keys whose overlay text equals the source text, sorted
/// ordinal.</param>
/// <param name="Diagnostics">Validation findings; missing/extra keys are reported in their own
/// lists rather than duplicated here.</param>
public sealed record OverlaySourceDiff(
    string SourceLocale,
    string Locale,
    string SourceHash,
    string? OverlaySourceHash,
    bool IsFresh,
    IReadOnlyList<string> MissingKeys,
    IReadOnlyList<string> ExtraKeys,
    IReadOnlyList<string> UntranslatedKeys,
    IReadOnlyList<ToolchainDiagnostic> Diagnostics)
{
    /// <summary>True when the overlay is fresh, complete, has no extra keys and validates
    /// without diagnostics.</summary>
    public bool IsApplicable =>
        IsFresh
        && MissingKeys.Count == 0
        && ExtraKeys.Count == 0
        && Diagnostics.Count == 0;
}

/// <summary>Revision diff between two overlay catalogs for the same locale.</summary>
/// <param name="Locale">The overlay locale.</param>
/// <param name="PreviousSourceHash">The previous overlay's declared source hash.</param>
/// <param name="CurrentSourceHash">The current overlay's declared source hash.</param>
/// <param name="SourceHashChanged">True when the two overlays declare different source hashes.</param>
/// <param name="Added">Keys added by the current overlay, ordered by key.</param>
/// <param name="Removed">Keys removed from the previous overlay, ordered by key.</param>
/// <param name="Changed">Keys whose text changed, ordered by key.</param>
/// <param name="UnchangedCount">Number of shared keys with identical text.</param>
/// <param name="Diagnostics">Validation findings for the inputs.</param>
public sealed record OverlayRevisionDiff(
    string Locale,
    string? PreviousSourceHash,
    string? CurrentSourceHash,
    bool SourceHashChanged,
    IReadOnlyList<OverlayKeyChange> Added,
    IReadOnlyList<OverlayKeyChange> Removed,
    IReadOnlyList<OverlayKeyChange> Changed,
    int UnchangedCount,
    IReadOnlyList<ToolchainDiagnostic> Diagnostics)
{
    /// <summary>True when any key was added, removed or changed.</summary>
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0 || Changed.Count > 0;
}

/// <summary>Deterministic overlay diff operations for authoring and review workflows.</summary>
public static class OverlayDiffer
{
    /// <summary>Compares a translation overlay against its source catalog.</summary>
    public static OverlaySourceDiff Diff(
        LocalizationCatalog source,
        LocalizationCatalog overlay,
        ToolchainLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(overlay);
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);

        if (string.Equals(overlay.Locale, source.Locale, StringComparison.Ordinal))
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
            includeKeySet: false);

        var missing = source.Messages.Keys
            .Where(key => !overlay.Messages.ContainsKey(key))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var extra = overlay.Messages.Keys
            .Where(key => !source.Messages.ContainsKey(key))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var untranslated = source.Messages.Keys
            .Where(key => overlay.Messages.TryGetValue(key, out var text)
                && string.Equals(text, source.Messages[key], StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        var isFresh = !string.Equals(overlay.Locale, source.Locale, StringComparison.Ordinal)
            && string.Equals(overlay.SourceLocale, source.Locale, StringComparison.Ordinal)
            && overlay.Provenance is not null
            && string.Equals(overlay.Provenance.SourceHash, source.ContentHash, StringComparison.Ordinal);

        return new OverlaySourceDiff(
            source.Locale,
            overlay.Locale,
            source.ContentHash,
            overlay.Provenance?.SourceHash,
            isFresh,
            new ReadOnlyCollection<string>(missing),
            new ReadOnlyCollection<string>(extra),
            new ReadOnlyCollection<string>(untranslated),
            diagnostics.ToList());
    }

    /// <summary>Diffs two overlay revisions for the same locale.</summary>
    public static OverlayRevisionDiff DiffOverlays(
        LocalizationCatalog previous,
        LocalizationCatalog current,
        ToolchainLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);

        ToolchainValidator.ValidateCatalogCore(previous, effective, diagnostics);
        ToolchainValidator.ValidateCatalogCore(current, effective, diagnostics);

        if (!string.Equals(previous.Locale, current.Locale, StringComparison.Ordinal)
            || !string.Equals(previous.SourceLocale, current.SourceLocale, StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidOverlay,
                $"Overlays must share locale and sourceLocale to be diffed ('{previous.Locale}'/'{previous.SourceLocale}' vs '{current.Locale}'/'{current.SourceLocale}').",
                locale: current.Locale);
        }

        var previousSourceHash = previous.Provenance?.SourceHash;
        var currentSourceHash = current.Provenance?.SourceHash;
        var sourceHashChanged = !string.Equals(previousSourceHash, currentSourceHash, StringComparison.Ordinal);
        if (!string.Equals(previous.Locale, current.Locale, StringComparison.Ordinal)
            || !string.Equals(previous.SourceLocale, current.SourceLocale, StringComparison.Ordinal))
        {
            return new OverlayRevisionDiff(
                current.Locale,
                previousSourceHash,
                currentSourceHash,
                sourceHashChanged,
                [],
                [],
                [],
                0,
                diagnostics.ToList());
        }

        var keys = new SortedSet<string>(previous.Messages.Keys, StringComparer.Ordinal);
        foreach (var key in current.Messages.Keys)
        {
            keys.Add(key);
        }

        var added = new List<OverlayKeyChange>();
        var removed = new List<OverlayKeyChange>();
        var changed = new List<OverlayKeyChange>();
        var unchanged = 0;
        foreach (var key in keys)
        {
            var hasPrevious = previous.Messages.TryGetValue(key, out var previousText);
            var hasCurrent = current.Messages.TryGetValue(key, out var currentText);
            if (!hasPrevious && hasCurrent)
            {
                added.Add(new OverlayKeyChange(key, null, currentText));
            }
            else if (hasPrevious && !hasCurrent)
            {
                removed.Add(new OverlayKeyChange(key, previousText, null));
            }
            else if (string.Equals(previousText, currentText, StringComparison.Ordinal))
            {
                unchanged++;
            }
            else
            {
                changed.Add(new OverlayKeyChange(key, previousText, currentText));
            }
        }

        return new OverlayRevisionDiff(
            current.Locale,
            previousSourceHash,
            currentSourceHash,
            sourceHashChanged,
            new ReadOnlyCollection<OverlayKeyChange>(added.ToArray()),
            new ReadOnlyCollection<OverlayKeyChange>(removed.ToArray()),
            new ReadOnlyCollection<OverlayKeyChange>(changed.ToArray()),
            unchanged,
            diagnostics.ToList());
    }
}
