using System.Collections.ObjectModel;
using System.Text.Json;
using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Result of a file/cache-based offline translation workflow: the validated overlay and
/// the deterministic cache document updated with the accepted machine translations. Human
/// overrides are applied to the overlay only and are never written into the machine cache.</summary>
/// <param name="Overlay">The final validated overlay catalog.</param>
/// <param name="Cache">The updated deterministic translation cache.</param>
public sealed record OfflineTranslationOutcome(
    LocalizationCatalog Overlay,
    OfflineTranslationCache Cache);

/// <summary>File-based offline translation workflow core: exports structured translation units
/// with target locale, source hash, glossary and context; combines a provider response file with
/// a deterministic source-hash-keyed cache; validates every candidate through the translation
/// pipeline; updates the cache only with accepted machine translations; and optionally applies
/// human override/review catalogs. Test-only providers are rejected here.</summary>
public static class OfflineTranslationWorkflow
{
    /// <summary>Exports a deterministic offline translation request document containing the
    /// target and source locales, source catalog hash, optional glossary and context, and the
    /// structured translation units (keys, source templates and argument requirements).</summary>
    public static ToolchainResult<byte[]> ExportRequestJson(
        LocalizationCatalog source,
        string targetLocale,
        TranslationGlossary? glossary = null,
        TranslationContext? context = null,
        ToolchainLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targetLocale);
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);

        ToolchainValidator.ValidateSourceCatalogCore(source, effective, diagnostics);
        var target = ValidateTargetLocale(source, targetLocale, diagnostics);
        TranslationInputValidator.ValidateGlossary(glossary, effective, diagnostics);
        TranslationInputValidator.ValidateContext(context, effective, diagnostics);
        if (diagnostics.HasDiagnostics || target is null)
        {
            return ToolchainResult<byte[]>.Failure(diagnostics.ToList());
        }

        var extracted = TranslationUnitExtractor.Extract(source, effective);
        if (!extracted.IsSuccess)
        {
            diagnostics.AddRange(extracted.Diagnostics);
            return ToolchainResult<byte[]>.Failure(diagnostics.ToList());
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, OfflineJson.CreateWriterOptions(indented: true)))
        {
            writer.WriteStartObject();
            writer.WriteNumber("format", 1);
            writer.WriteString("targetLocale", target);
            writer.WriteString("sourceLocale", source.Locale);
            writer.WriteString("sourceHash", source.ContentHash);
            if (glossary is not null)
            {
                writer.WritePropertyName("glossary");
                OfflineTranslationMetadata.WriteGlossary(writer, glossary);
            }

            if (context is not null)
            {
                writer.WritePropertyName("context");
                OfflineTranslationMetadata.WriteContext(writer, context);
            }

            TranslationUnitJson.WriteUnitsArray(writer, extracted.Value!.Units, "units");
            writer.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return ToolchainResult<byte[]>.Success(stream.ToArray());
    }

    /// <summary>Runs the offline file/cache workflow. Supply a parsed provider
    /// <paramref name="response"/> and/or a fresh <paramref name="cache"/> entry for the target
    /// locale and current source hash. When both are supplied, fresh cached messages with matching
    /// provider metadata fill keys not present in the response, and the response overrides cached
    /// keys. The accepted machine translations update <paramref name="cache"/>; optional
    /// <paramref name="humanOverrides"/> then merge over the machine overlay using
    /// <see cref="HumanOverrideMerger"/>.</summary>
    public static ToolchainResult<OfflineTranslationOutcome> Translate(
        LocalizationCatalog source,
        string targetLocale,
        TranslationResponse? response = null,
        OfflineTranslationCache? cache = null,
        TranslationGlossary? glossary = null,
        TranslationContext? context = null,
        LocalizationCatalog? humanOverrides = null,
        ToolchainLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targetLocale);
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);

        ToolchainValidator.ValidateSourceCatalogCore(source, effective, diagnostics);
        var target = ValidateTargetLocale(source, targetLocale, diagnostics);
        TranslationInputValidator.ValidateGlossary(glossary, effective, diagnostics);
        TranslationInputValidator.ValidateContext(context, effective, diagnostics);
        if (diagnostics.HasDiagnostics || target is null)
        {
            return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
        }

        if (response is null && cache is null)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.ProviderFailure,
                "No offline translation response or cache was supplied.",
                locale: target);
            return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
        }

        string providerId;
        string model;
        string version;
        IReadOnlyDictionary<string, string> provided;
        try
        {
            if (response is not null)
            {
                if (!ValidateResponse(response, target, source, effective, diagnostics))
                {
                    return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
                }

                if (response.Translations is null)
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.ProviderFailure,
                        "Offline translation response has null translations.",
                        locale: target);
                    return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
                }

                providerId = response.Provider;
                model = response.Model;
                version = response.Version;
                var combined = new SortedDictionary<string, string>(StringComparer.Ordinal);
                if (cache is not null)
                {
                    var cached = cache.FindFresh(target, source.Locale, source.ContentHash);
                    if (cached is not null
                        && !ProviderPolicy.IsTestOnly(cached.Provider)
                        && string.Equals(cached.Provider, providerId, StringComparison.Ordinal)
                        && string.Equals(cached.Model, model, StringComparison.Ordinal)
                        && string.Equals(cached.Version, version, StringComparison.Ordinal)
                        && cached.Messages is not null)
                    {
                        foreach (var pair in cached.Messages)
                        {
                            combined[pair.Key] = pair.Value;
                        }
                    }
                }

                foreach (var pair in response.Translations)
                {
                    combined[pair.Key] = pair.Value;
                }

                provided = new ReadOnlyDictionary<string, string>(combined);
            }
            else
            {
                var entry = cache!.FindFresh(target, source.Locale, source.ContentHash);
                if (entry is null)
                {
                    if (cache.Entries.Any(item => string.Equals(item.Locale, target, StringComparison.Ordinal)))
                    {
                        diagnostics.Add(
                            ToolchainDiagnosticCode.StaleSourceHash,
                            $"Cached translations for locale '{target}' are stale for source hash '{source.ContentHash}'.",
                            locale: target);
                    }
                    else
                    {
                        diagnostics.Add(
                            ToolchainDiagnosticCode.ProviderFailure,
                            $"No cached translations are available for locale '{target}' and source hash '{source.ContentHash}'.",
                            locale: target);
                    }

                    return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
                }

                if (entry.Messages is null)
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.ProviderFailure,
                        "Offline translation cache entry has null messages.",
                        locale: target);
                    return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
                }

                providerId = entry.Provider;
                model = entry.Model;
                version = entry.Version;
                provided = entry.Messages;
            }
        }
        catch (Exception exception)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.ProviderFailure,
                $"Offline translation input could not be read: {exception.GetType().Name}: {exception.Message}");
            return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
        }

        if (ProviderPolicy.IsTestOnly(providerId))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidProvenance,
                "Test-only provider metadata cannot be used by the offline publication workflow.",
                locale: target);
            return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
        }

        if (!OfflineJson.ValidateProviderMetadata(providerId, model, version, effective, diagnostics))
        {
            return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
        }

        var provider = new CollectedTranslationProvider(providerId, model, version, provided);
        var translated = TranslationPipeline.Translate(
            source,
            target,
            provider,
            glossary,
            context,
            TranslationProvenanceKind.MachineProvisional,
            effective,
            cancellationToken);
        if (!translated.IsSuccess)
        {
            diagnostics.AddRange(translated.Diagnostics);
            return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
        }

        var machineOverlay = translated.Value!;
        var existingCache = cache ?? OfflineTranslationCache.Empty;
        var maxLocales = effective.EffectiveMaxLocales;
        if (existingCache.Entries.Count > maxLocales)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.LimitExceeded,
                $"Translation cache contains more than {maxLocales} locale entries.");
            return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
        }

        var hasExistingLocale = existingCache.Entries.Any(
            entry => string.Equals(entry.Locale, target, StringComparison.Ordinal));
        if (!hasExistingLocale && existingCache.Entries.Count >= maxLocales)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.LimitExceeded,
                $"Updating the translation cache would exceed the configured limit of {maxLocales} locale entries.");
            return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
        }

        var cachedMessages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in machineOverlay.Messages)
        {
            cachedMessages[pair.Key] = pair.Value;
        }

        var updatedCache = existingCache.WithEntry(new TranslationCacheEntry(
            target,
            source.Locale,
            source.ContentHash,
            providerId,
            model,
            version,
            new ReadOnlyDictionary<string, string>(cachedMessages)));

        var finalOverlay = machineOverlay;
        if (humanOverrides is not null)
        {
            var merged = HumanOverrideMerger.Merge(source, machineOverlay, humanOverrides, effective);
            if (!merged.IsSuccess)
            {
                diagnostics.AddRange(merged.Diagnostics);
                return ToolchainResult<OfflineTranslationOutcome>.Failure(diagnostics.ToList());
            }

            finalOverlay = merged.Value!;
        }

        return ToolchainResult<OfflineTranslationOutcome>.Success(
            new OfflineTranslationOutcome(finalOverlay, updatedCache));
    }

    private static string? ValidateTargetLocale(
        LocalizationCatalog source,
        string targetLocale,
        DiagnosticBag diagnostics)
    {
        if (!LocalizationLocale.TryNormalize(targetLocale, out var target))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidLocale,
                $"Target locale '{targetLocale}' is not a valid locale tag.",
                locale: targetLocale);
            return null;
        }

        if (string.Equals(target, source.Locale, StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidLocale,
                $"Target locale '{target}' must differ from the source locale.",
                locale: target);
            return null;
        }

        return target;
    }

    private static bool ValidateResponse(
        TranslationResponse response,
        string target,
        LocalizationCatalog source,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        var valid = true;
        if (!LocalizationLocale.TryNormalize(response.Locale, out var responseLocale))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidLocale,
                $"Response locale '{response.Locale}' is not a valid locale tag.",
                locale: response.Locale);
            valid = false;
        }
        else if (!string.Equals(responseLocale, target, StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidLocale,
                $"Response locale '{response.Locale}' does not match target locale '{target}'.",
                locale: response.Locale);
            valid = false;
        }

        if (!LocalizationLocale.TryNormalize(response.SourceLocale, out var responseSourceLocale))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidLocale,
                $"Response sourceLocale '{response.SourceLocale}' is not a valid locale tag.",
                locale: response.Locale);
            valid = false;
        }
        else if (!string.Equals(responseSourceLocale, source.Locale, StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.SourceLocaleMismatch,
                $"Response sourceLocale '{response.SourceLocale}' does not match source locale '{source.Locale}'.",
                locale: response.Locale);
            valid = false;
        }

        if (!string.Equals(response.SourceHash, source.ContentHash, StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.StaleSourceHash,
                $"Response source hash '{response.SourceHash}' does not match source hash '{source.ContentHash}'.",
                locale: response.Locale);
            valid = false;
        }

        valid &= OfflineJson.ValidateProviderMetadata(
            response.Provider,
            response.Model,
            response.Version,
            limits,
            diagnostics);
        return valid;
    }

    private sealed class CollectedTranslationProvider(
        string provider,
        string model,
        string version,
        IReadOnlyDictionary<string, string> translations) : ITranslationProvider
    {
        public string Provider { get; } = provider;

        public string Model { get; } = model;

        public string Version { get; } = version;

        public TranslationProviderResult Translate(
            TranslationRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            return TranslationProviderResult.Success(translations);
        }
    }
}
