using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Offline batch translation pipeline: extracts structured units, calls an in-process
/// provider, validates every returned template and required target-locale CLDR plural category,
/// and only then materializes a deterministic overlay catalog with machine provenance and source
/// hash. Any missing, extra, malformed, structurally mismatched or stale output fails closed
/// without a partial overlay. Test-only providers stay provisional, carry a reserved test-only
/// marker and cannot be marked machine-reviewed.</summary>
public static class TranslationPipeline
{
    private sealed record ProviderMetadata(string? Provider, string? Model, string? Version, bool IsTestOnly);

    /// <summary>Translates a source catalog into a validated overlay catalog for
    /// <paramref name="targetLocale"/> using <paramref name="provider"/>. The provider metadata
    /// and <paramref name="provenanceKind"/> (machine-provisional or machine-reviewed) are
    /// recorded with the source catalog content hash. A test-only provider is only accepted with
    /// machine-provisional provenance and its output is marked with the <c>test-only:</c>
    /// provider prefix.</summary>
    public static ToolchainResult<LocalizationCatalog> Translate(
        LocalizationCatalog source,
        string targetLocale,
        ITranslationProvider provider,
        TranslationGlossary? glossary = null,
        TranslationContext? context = null,
        TranslationProvenanceKind provenanceKind = TranslationProvenanceKind.MachineProvisional,
        ToolchainLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(targetLocale);
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);

        if (provenanceKind is not (TranslationProvenanceKind.MachineProvisional or TranslationProvenanceKind.MachineReviewed))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidProvenance,
                $"Translation pipeline provenance must be machine-provisional or machine-reviewed, not '{provenanceKind}'.");
        }

        string? normalizedTarget = null;
        if (!LocalizationLocale.TryNormalize(targetLocale, out normalizedTarget))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidLocale,
                $"Target locale '{targetLocale}' is not a valid locale tag.",
                locale: targetLocale);
        }
        else if (string.Equals(normalizedTarget, source.Locale, StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidLocale,
                $"Target locale '{normalizedTarget}' must differ from the source locale.",
                locale: normalizedTarget);
        }

        ToolchainValidator.ValidateSourceCatalogCore(source, effective, diagnostics);
        TranslationInputValidator.ValidateGlossary(glossary, effective, diagnostics);
        TranslationInputValidator.ValidateContext(context, effective, diagnostics);
        if (diagnostics.HasDiagnostics)
        {
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        var metadata = ReadProviderMetadata(provider, diagnostics);
        if (metadata is null)
        {
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        if (metadata.IsTestOnly && provenanceKind != TranslationProvenanceKind.MachineProvisional)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidProvenance,
                $"Test-only provider '{metadata.Provider ?? "unknown"}' cannot be marked '{provenanceKind}'; test-only output must remain machine-provisional.");
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        var extracted = TranslationUnitExtractor.Extract(source, effective);
        if (!extracted.IsSuccess)
        {
            diagnostics.AddRange(extracted.Diagnostics);
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        var request = new TranslationRequest(
            normalizedTarget!,
            source.Locale,
            source.ContentHash,
            extracted.Value!.Units,
            glossary,
            context,
            effective);

        TranslationProviderResult? providerResult;
        try
        {
            providerResult = provider.Translate(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.ProviderFailure,
                $"Translation provider threw {exception.GetType().Name}: {exception.Message}");
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        var translations = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!TryCollectProviderOutput(
                source,
                normalizedTarget!,
                extracted.Value.Units,
                providerResult,
                effective,
                diagnostics,
                translations))
        {
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        var providerId = metadata.IsTestOnly
            ? ProviderPolicy.MarkTestOnly(metadata.Provider)
            : metadata.Provider;
        var provenance = new TranslationProvenance(
            provenanceKind,
            providerId,
            metadata.Model,
            metadata.Version,
            source.ContentHash);
        var created = LocalizationCatalog.Create(
            normalizedTarget!,
            translations,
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

        var validation = new DiagnosticBag(effective.EffectiveMaxDiagnostics);
        ToolchainValidator.ValidateOverlayCore(
            source,
            created.Catalog!,
            effective,
            validation,
            allowSubset: false,
            includeKeySet: true,
            allowTestOnly: metadata.IsTestOnly);
        if (validation.HasDiagnostics)
        {
            diagnostics.AddRange(validation.ToList());
            return ToolchainResult<LocalizationCatalog>.Failure(diagnostics.ToList());
        }

        return ToolchainResult<LocalizationCatalog>.Success(created.Catalog!);
    }

    private static ProviderMetadata? ReadProviderMetadata(
        ITranslationProvider provider,
        DiagnosticBag diagnostics)
    {
        try
        {
            var providerId = provider.Provider;
            var model = provider.Model;
            var version = provider.Version;
            var isTestOnly = provider.IsTestOnly || ProviderPolicy.IsTestOnly(providerId);
            return new ProviderMetadata(providerId, model, version, isTestOnly);
        }
        catch (Exception exception)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.ProviderFailure,
                $"Translation provider metadata could not be read: {exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    private static bool TryCollectProviderOutput(
        LocalizationCatalog source,
        string targetLocale,
        IReadOnlyList<TranslationUnit> units,
        TranslationProviderResult? providerResult,
        ToolchainLimits limits,
        DiagnosticBag diagnostics,
        SortedDictionary<string, string> translations)
    {
        try
        {
            if (providerResult is null)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.ProviderFailure,
                    "Translation provider returned a null result.");
                return false;
            }

            var providerDiagnostics = providerResult.Diagnostics;
            if (providerDiagnostics is null)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.ProviderFailure,
                    "Translation provider returned null diagnostics.");
                return false;
            }

            var maxDiagnostics = limits.EffectiveMaxDiagnostics;
            var diagnosticCount = 0;
            foreach (var diagnostic in providerDiagnostics)
            {
                if (diagnostic is null)
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.ProviderFailure,
                        "Translation provider returned a null diagnostic entry.");
                    return false;
                }

                diagnostics.Add(diagnostic);
                diagnosticCount++;
                if (diagnosticCount > maxDiagnostics)
                {
                    break;
                }
            }

            if (diagnostics.HasDiagnostics)
            {
                return false;
            }

            var rawTranslations = providerResult.Translations;
            if (rawTranslations is null)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.ProviderFailure,
                    "Translation provider returned null translations.");
                return false;
            }

            foreach (var unit in units)
            {
                if (!rawTranslations.TryGetValue(unit.Key, out var text))
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.MissingTranslation,
                        $"Provider returned no translation for key '{unit.Key}'.",
                        unit.Key,
                        locale: targetLocale);
                    continue;
                }

                if (text is null)
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.MalformedTranslation,
                        $"Provider returned a null translation for key '{unit.Key}'.",
                        unit.Key,
                        locale: targetLocale);
                    continue;
                }

                translations[unit.Key] = text;
            }

            var maxKeyLength = limits.EffectiveLocalization.MaxKeyLength;
            var maxKeyScan = source.Messages.Count + maxDiagnostics + 1L;
            long scannedKeys = 0;
            var extraCount = 0;
            foreach (var key in rawTranslations.Keys)
            {
                scannedKeys++;
                if (scannedKeys > maxKeyScan)
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.ProviderFailure,
                        "Translation provider returned more keys than the configured bounds permit.");
                    break;
                }

                if (key is null)
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.ProviderFailure,
                        "Translation provider returned a null translation key.");
                    continue;
                }

                if (source.Messages.ContainsKey(key))
                {
                    continue;
                }

                var displayKey = DiagnosticBag.BoundValue(
                    key,
                    Math.Min(maxKeyLength, DiagnosticBag.MaxFieldLength));
                if (key.Length > maxKeyLength)
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.ExtraKey,
                        $"Provider returned a key longer than the limit of {maxKeyLength} characters.",
                        displayKey,
                        locale: targetLocale);
                }
                else
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.ExtraKey,
                        $"Provider returned key '{displayKey}' that is not in the source catalog.",
                        displayKey,
                        locale: targetLocale);
                }

                extraCount++;
                if (extraCount > maxDiagnostics)
                {
                    break;
                }
            }

            return !diagnostics.HasDiagnostics;
        }
        catch (Exception exception)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.ProviderFailure,
                $"Translation provider result could not be read: {exception.GetType().Name}: {exception.Message}");
            return false;
        }
    }
}
