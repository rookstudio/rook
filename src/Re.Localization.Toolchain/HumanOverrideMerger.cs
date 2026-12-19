using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Merges human-authored overrides over a validated machine or human overlay. Overrides
/// are applied key-by-key; the final overlay must be complete and fresh for the current source
/// catalog. The resulting catalog provenance follows the merge semantics:
/// <list type="bullet">
/// <item><description>If every final key came from a human override, provenance is
/// <see cref="TranslationProvenanceKind.Human"/>.</description></item>
/// <item><description>If a human base is extended or partially overridden, provenance stays
/// <see cref="TranslationProvenanceKind.Human"/>.</description></item>
/// <item><description>If any key came from a machine-provisional or machine-reviewed base and
/// human overrides were applied, provenance is
/// <see cref="TranslationProvenanceKind.MachineReviewed"/> with the base provider, model and
/// version preserved.</description></item>
/// <item><description>With no overrides and only a machine-provisional base, provenance stays
/// <see cref="TranslationProvenanceKind.MachineProvisional"/>.</description></item>
/// </list>
/// Stale or structurally invalid bases, stale or non-human overrides, and partial final overlays
/// fail closed.</summary>
public static class HumanOverrideMerger
{
    /// <summary>Merges <paramref name="humanOverrides"/> over an optional complete
    /// <paramref name="baseOverlay"/>.</summary>
    public static ToolchainResult<LocalizationCatalog> Merge(
        LocalizationCatalog source,
        LocalizationCatalog? baseOverlay,
        LocalizationCatalog humanOverrides,
        ToolchainLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(humanOverrides);
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);

        ToolchainValidator.ValidateSourceCatalogCore(source, effective, diagnostics);
        ToolchainValidator.ValidateCatalogCore(humanOverrides, effective, diagnostics);

        if (humanOverrides.Provenance is not null
            && humanOverrides.Provenance.Kind != TranslationProvenanceKind.Human)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidOverride,
                $"Human override catalog must use Human provenance, not '{humanOverrides.Provenance.Kind}'.",
                locale: humanOverrides.Locale);
        }

        if (string.Equals(humanOverrides.Locale, source.Locale, StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidOverride,
                $"Human override locale '{humanOverrides.Locale}' must differ from source locale '{source.Locale}'.",
                locale: humanOverrides.Locale);
        }

        if (baseOverlay is not null)
        {
            ToolchainValidator.ValidateCatalogCore(baseOverlay, effective, diagnostics);
            if (baseOverlay.Provenance?.Provider is { } baseProvider
                && ProviderPolicy.IsTestOnly(baseProvider))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidOverride,
                    "Test-only provider output cannot be promoted to reviewed or human provenance.",
                    locale: baseOverlay.Locale);
            }

            if (string.Equals(baseOverlay.Locale, source.Locale, StringComparison.Ordinal))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidOverlay,
                    $"Base overlay locale '{baseOverlay.Locale}' must differ from source locale '{source.Locale}'.",
                    locale: baseOverlay.Locale);
            }

            if (!string.Equals(baseOverlay.Locale, humanOverrides.Locale, StringComparison.Ordinal))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidOverride,
                    $"Human override locale '{humanOverrides.Locale}' does not match base overlay locale '{baseOverlay.Locale}'.",
                    locale: humanOverrides.Locale);
            }

            ToolchainValidator.ValidateOverlayCore(
                source,
                baseOverlay,
                effective,
                diagnostics,
                allowSubset: false,
                includeKeySet: true);
        }

        ToolchainValidator.ValidateOverlayCore(
            source,
            humanOverrides,
            effective,
            diagnostics,
            allowSubset: true,
            includeKeySet: true);

        if (diagnostics.HasDiagnostics)
        {
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        var merged = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (baseOverlay is not null)
        {
            foreach (var pair in baseOverlay.Messages)
            {
                merged.Add(pair.Key, pair.Value);
            }
        }

        foreach (var pair in humanOverrides.Messages)
        {
            merged[pair.Key] = pair.Value;
        }

        foreach (var key in source.Messages.Keys.Order(StringComparer.Ordinal))
        {
            if (!merged.ContainsKey(key))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.MissingKey,
                    $"Merged overlay is missing source key '{key}'.",
                    key,
                    locale: humanOverrides.Locale);
            }
        }

        if (diagnostics.HasDiagnostics)
        {
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        var provenance = BuildProvenance();
        var created = LocalizationCatalog.Create(
            humanOverrides.Locale,
            merged,
            source.Locale,
            provenance,
            effective.EffectiveLocalization);
        foreach (var diagnostic in created.Diagnostics)
        {
            diagnostics.Add(CoreDiagnosticMapping.ToTranslation(diagnostic));
        }

        if (!created.IsSuccess || diagnostics.HasDiagnostics)
        {
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        var validation = ToolchainValidator.ValidateOverlay(source, created.Catalog!, effective);
        if (!validation.IsValid)
        {
            diagnostics.AddRange(validation.Diagnostics);
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        return ToolchainResult<LocalizationCatalog>.Success(created.Catalog!);

        TranslationProvenance BuildProvenance()
        {
            if (humanOverrides.Messages.Count == merged.Count)
            {
                return new TranslationProvenance(
                    TranslationProvenanceKind.Human,
                    SourceHash: source.ContentHash);
            }

            if (baseOverlay?.Provenance is not { } baseProvenance)
            {
                return new TranslationProvenance(
                    TranslationProvenanceKind.Human,
                    SourceHash: source.ContentHash);
            }

            if (baseProvenance.Kind == TranslationProvenanceKind.Human)
            {
                return new TranslationProvenance(
                    TranslationProvenanceKind.Human,
                    baseProvenance.Provider,
                    baseProvenance.Model,
                    baseProvenance.Version,
                    source.ContentHash);
            }

            if (humanOverrides.Messages.Count > 0
                || baseProvenance.Kind == TranslationProvenanceKind.MachineReviewed)
            {
                return new TranslationProvenance(
                    TranslationProvenanceKind.MachineReviewed,
                    baseProvenance.Provider,
                    baseProvenance.Model,
                    baseProvenance.Version,
                    source.ContentHash);
            }

            return baseProvenance with { SourceHash = source.ContentHash };
        }
    }
}
