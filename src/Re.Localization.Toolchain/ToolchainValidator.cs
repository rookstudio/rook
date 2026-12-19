using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Validates catalogs and translation overlays against Re.Localization's data contract,
/// adding fail-closed source and target-locale CLDR plural category coverage, test-only provider
/// provenance rules and strict overlay checks (key coverage, argument names/kinds/styles, select
/// options, explicit plural branches, provenance and source-hash freshness).</summary>
public static class ToolchainValidator
{
    /// <summary>Revalidates a catalog instance against Re.Localization and the supplied toolchain
    /// bounds.</summary>
    public static ToolchainValidationResult ValidateCatalog(
        LocalizationCatalog catalog,
        ToolchainLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);
        ValidateCatalogCore(catalog, effective, diagnostics);
        return diagnostics.HasDiagnostics
            ? ToolchainValidationResult.Failure(diagnostics.ToList())
            : ToolchainValidationResult.Success;
    }

    /// <summary>Validates a catalog as the canonical source catalog: it must be valid, carry the
    /// source locale (<see cref="LocalizationCatalog.IsSourceCatalog"/>), declare any source hash
    /// consistently, and define every CLDR plural and ordinal category its own locale can select
    /// for every plural or selectordinal expression.</summary>
    public static ToolchainValidationResult ValidateSourceCatalog(
        LocalizationCatalog catalog,
        ToolchainLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);
        ValidateSourceCatalogCore(catalog, effective, diagnostics);
        return diagnostics.HasDiagnostics
            ? ToolchainValidationResult.Failure(diagnostics.ToList())
            : ToolchainValidationResult.Success;
    }

    /// <summary>Strictly validates a translation overlay against its source catalog. The overlay
    /// must be fresh (source hash matches the source catalog), complete (full key coverage with
    /// no extra keys), correctly provenanced and not produced by a test-only provider,
    /// structurally equivalent, and must define every CLDR plural category the target locale can
    /// select for every plural or selectordinal expression. Any finding rejects the overlay
    /// fail-closed.</summary>
    public static ToolchainValidationResult ValidateOverlay(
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

        ValidateOverlayCore(
            source,
            overlay,
            effective,
            diagnostics,
            allowSubset: false,
            includeKeySet: true,
            allowTestOnly: false);
        return diagnostics.HasDiagnostics
            ? ToolchainValidationResult.Failure(diagnostics.ToList())
            : ToolchainValidationResult.Success;
    }

    internal static void ValidateCatalogCore(
        LocalizationCatalog catalog,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        var core = LocalizationValidator.ValidateCatalog(catalog, limits.EffectiveLocalization);
        foreach (var diagnostic in core.Diagnostics)
        {
            diagnostics.Add(CoreDiagnosticMapping.ToCatalog(diagnostic));
        }

        ValidateTestOnlyProvenance(catalog, diagnostics);
    }

    internal static void ValidateSourceCatalogCore(
        LocalizationCatalog catalog,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        ValidateCatalogCore(catalog, limits, diagnostics);
        if (!catalog.IsSourceCatalog)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.SourceLocaleMismatch,
                $"Source catalog locale '{catalog.Locale}' must equal its sourceLocale '{catalog.SourceLocale}'.",
                locale: catalog.Locale);
        }

        if (catalog.Provenance?.SourceHash is { } declaredHash
            && !string.Equals(declaredHash, catalog.ContentHash, StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.StaleSourceHash,
                $"Source catalog declares source hash '{declaredHash}' but its content hash is '{catalog.ContentHash}'.",
                locale: catalog.Locale);
        }

        if (catalog.IsSourceCatalog)
        {
            ValidateCatalogPluralCategories(catalog, limits, diagnostics);
        }
    }

    internal static void ValidateOverlayCore(
        LocalizationCatalog source,
        LocalizationCatalog overlay,
        ToolchainLimits limits,
        DiagnosticBag diagnostics,
        bool allowSubset,
        bool includeKeySet,
        bool allowTestOnly = false)
    {
        ValidateTestOnlyProvenance(source, diagnostics);
        if (source.IsSourceCatalog)
        {
            ValidateCatalogPluralCategories(source, limits, diagnostics);
        }

        if (overlay.Provenance?.Provider is { } provider && ProviderPolicy.IsTestOnly(provider))
        {
            if (!allowTestOnly)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidProvenance,
                    "Test-only provider output is provisional fixture data and is not a publishable overlay.",
                    locale: overlay.Locale);
            }
        }

        ValidateTestOnlyProvenance(overlay, diagnostics);

        var options = new LocalizationOverlayOptions { AllowSubset = allowSubset };
        var core = LocalizationValidator.ValidateOverlay(
            source,
            overlay,
            options,
            limits.EffectiveLocalization);

        foreach (var diagnostic in core.Diagnostics)
        {
            var mapped = CoreDiagnosticMapping.ToOverlay(diagnostic, source, overlay, includeKeySet);
            if (mapped is not null)
            {
                diagnostics.Add(mapped);
            }
        }

        ValidateRequiredPluralCategories(source, overlay, limits, diagnostics);
    }

    private static void ValidateTestOnlyProvenance(
        LocalizationCatalog catalog,
        DiagnosticBag diagnostics)
    {
        if (catalog.Provenance is { Provider: { } provider, Kind: var kind }
            && ProviderPolicy.IsTestOnly(provider)
            && kind != TranslationProvenanceKind.MachineProvisional)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidProvenance,
                $"Test-only provider metadata cannot use provenance kind '{kind}'; test-only output must remain machine-provisional.",
                locale: catalog.Locale);
        }
    }

    private static void ValidateCatalogPluralCategories(
        LocalizationCatalog catalog,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        foreach (var key in catalog.Messages.Keys.Order(StringComparer.Ordinal))
        {
            if (!TryParseLayout(catalog.Messages[key], limits, out var layout))
            {
                continue;
            }

            Visit(layout.Parts, key, catalog.Locale);

            void Visit(IReadOnlyList<MessagePart> parts, string messageKey, string locale)
            {
                foreach (var part in parts)
                {
                    switch (part)
                    {
                        case PluralPart plural:
                            ValidatePluralPart(plural, messageKey, locale, diagnostics);
                            foreach (var branch in plural.Branches)
                            {
                                Visit(branch.Body, messageKey, locale);
                            }

                            break;
                        case SelectPart select:
                            foreach (var branch in select.Branches)
                            {
                                Visit(branch.Body, messageKey, locale);
                            }

                            break;
                    }
                }
            }
        }
    }

    private static void ValidateRequiredPluralCategories(
        LocalizationCatalog source,
        LocalizationCatalog overlay,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        foreach (var key in source.Messages.Keys.Order(StringComparer.Ordinal))
        {
            if (!overlay.Messages.TryGetValue(key, out var translationText))
            {
                continue;
            }

            if (!TryParseLayout(source.Messages[key], limits, out var sourceLayout)
                || !TryParseLayout(translationText, limits, out var translationLayout))
            {
                continue;
            }

            var sourcePluralArguments = new HashSet<string>(StringComparer.Ordinal);
            var sourceOrdinalArguments = new HashSet<string>(StringComparer.Ordinal);
            foreach (var argument in sourceLayout.Arguments)
            {
                foreach (var kind in argument.Kinds)
                {
                    if (kind == MessageArgumentKind.Plural)
                    {
                        sourcePluralArguments.Add(argument.Name);
                    }
                    else if (kind == MessageArgumentKind.SelectOrdinal)
                    {
                        sourceOrdinalArguments.Add(argument.Name);
                    }
                }
            }

            Visit(translationLayout.Parts, key, overlay.Locale);

            void Visit(IReadOnlyList<MessagePart> parts, string messageKey, string locale)
            {
                foreach (var part in parts)
                {
                    switch (part)
                    {
                        case PluralPart plural:
                            var sourceUsesKind = plural.IsOrdinal
                                ? sourceOrdinalArguments.Contains(plural.Name)
                                : sourcePluralArguments.Contains(plural.Name);
                            if (sourceUsesKind)
                            {
                                ValidatePluralPart(plural, messageKey, locale, diagnostics);
                            }

                            foreach (var branch in plural.Branches)
                            {
                                Visit(branch.Body, messageKey, locale);
                            }

                            break;
                        case SelectPart select:
                            foreach (var branch in select.Branches)
                            {
                                Visit(branch.Body, messageKey, locale);
                            }

                            break;
                    }
                }
            }
        }
    }

    private static void ValidatePluralPart(
        PluralPart plural,
        string messageKey,
        string locale,
        DiagnosticBag diagnostics)
    {
        if (!PluralCategoryPolicy.TryGetRequiredCategories(locale, plural.IsOrdinal, out var required))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.UnsupportedLocale,
                $"Locale '{locale}' has no bundled CLDR {(plural.IsOrdinal ? "ordinal" : "cardinal")} plural categories; the catalog cannot be verified fail-closed.",
                messageKey,
                plural.Name,
                locale);
            return;
        }

        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var branch in plural.Branches)
        {
            if (branch.ExplicitValue is null)
            {
                present.Add(branch.Selector);
            }
        }

        foreach (var category in required)
        {
            if (!present.Contains(category))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.MissingPluralCategory,
                    $"Message key '{messageKey}' argument '{plural.Name}' is missing required CLDR {(plural.IsOrdinal ? "ordinal" : "cardinal")} category '{category}' for locale '{locale}'.",
                    messageKey,
                    plural.Name,
                    locale);
            }
        }
    }

    private static bool TryParseLayout(string message, ToolchainLimits limits, out MessageLayout layout)
    {
        layout = null!;
        try
        {
            var parts = TemplateParser.Parse(message, limits.EffectiveLocalization);
            layout = TemplateParser.BuildLayout(parts);
            return true;
        }
        catch (TemplateParseException)
        {
            return false;
        }
    }
}
