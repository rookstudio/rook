using System.Globalization;

namespace Re.Localization;

/// <summary>Options for validating a translation overlay against its source catalog.</summary>
public sealed record LocalizationOverlayOptions
{
    /// <summary>Strict format: the translation must contain every source key and no extra keys.</summary>
    public static LocalizationOverlayOptions Strict { get; } = new();

    /// <summary>When true, a translation may omit source keys and resolve them from the fallback
    /// chain at runtime. Unknown extra keys are still rejected.</summary>
    public bool AllowSubset { get; init; }
}

/// <summary>Data-only validation for keys, messages, catalogs and translation overlays. No
/// catalog text is executed, evaluated or interpreted as code.</summary>
public static class LocalizationValidator
{
    /// <summary>Validates one dotted message key against the configured bounds.</summary>
    public static LocalizationValidationResult ValidateKey(string key, LocalizationLimits? limits = null)
    {
        var diagnostics = new List<LocalizationDiagnostic>();
        LocalizationRules.ValidateKey(key, limits ?? LocalizationLimits.Default, diagnostics);
        return diagnostics.Count == 0 ? LocalizationValidationResult.Success : new LocalizationValidationResult(diagnostics);
    }

    /// <summary>Validates one ICU message template and its plain-text policy.</summary>
    public static LocalizationValidationResult ValidateMessage(string message, LocalizationLimits? limits = null) =>
        MessageFormatter.Validate(message, limits);

    /// <summary>Revalidates a catalog's contents against the supplied limits. Catalogs returned
    /// by <see cref="LocalizationCatalog.Create"/> or <see cref="LocalizationCatalogJson"/> are
    /// already valid; this method lets a consumer apply tighter limits or audit an instance.</summary>
    public static LocalizationValidationResult ValidateCatalog(
        LocalizationCatalog catalog,
        LocalizationLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var effectiveLimits = limits ?? LocalizationLimits.Default;
        var diagnostics = new List<LocalizationDiagnostic>();
        ValidateCatalogCore(catalog, effectiveLimits, diagnostics);
        return diagnostics.Count == 0 ? LocalizationValidationResult.Success : new LocalizationValidationResult(diagnostics);
    }

    /// <summary>Validates a translated catalog against its canonical source catalog: source
    /// locale relation, provenance and source hash for non-source locales, key coverage (full
    /// coverage by default; subset only with <see cref="LocalizationOverlayOptions.AllowSubset"/>),
    /// argument names, argument kinds, formatting styles, select option sets and explicit plural
    /// and selectordinal <c>=N</c> branches. Locale-specific plural and ordinal category
    /// differences are accepted because categories vary by language.</summary>
    public static LocalizationValidationResult ValidateOverlay(
        LocalizationCatalog source,
        LocalizationCatalog translation,
        LocalizationOverlayOptions? options = null,
        LocalizationLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(translation);
        var effectiveOptions = options ?? LocalizationOverlayOptions.Strict;
        var effectiveLimits = limits ?? LocalizationLimits.Default;
        var diagnostics = new List<LocalizationDiagnostic>();

        ValidateCatalogCore(source, effectiveLimits, diagnostics);
        ValidateCatalogCore(translation, effectiveLimits, diagnostics);

        if (!source.IsSourceCatalog)
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.SourceLocaleMismatch,
                $"Source catalog locale '{source.Locale}' must equal its sourceLocale '{source.SourceLocale}'.",
                Locale: source.Locale));
        }

        if (!string.Equals(translation.SourceLocale, source.Locale, StringComparison.Ordinal))
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.SourceLocaleMismatch,
                $"Translation sourceLocale '{translation.SourceLocale}' does not match source catalog locale '{source.Locale}'.",
                Locale: translation.Locale));
        }

        var sameLocale = string.Equals(translation.Locale, source.Locale, StringComparison.Ordinal);
        if (!sameLocale)
        {
            if (translation.Provenance is null)
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.MissingProvenance,
                    $"Non-source catalog for locale '{translation.Locale}' must carry provenance.",
                    Locale: translation.Locale));
            }
            else if (translation.Provenance.SourceHash is null)
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.MissingSourceHash,
                    $"Non-source catalog for locale '{translation.Locale}' must declare a source hash.",
                    Locale: translation.Locale));
            }
            else if (!string.Equals(translation.Provenance.SourceHash, source.ContentHash, StringComparison.Ordinal))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.SourceHashMismatch,
                    $"Translation source hash '{translation.Provenance.SourceHash}' does not match source content hash '{source.ContentHash}'.",
                    Locale: translation.Locale));
            }
        }
        else if (translation.Provenance is { SourceHash: { } declaredHash }
            && !string.Equals(declaredHash, source.ContentHash, StringComparison.Ordinal))
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.SourceHashMismatch,
                $"Catalog source hash '{declaredHash}' does not match source content hash '{source.ContentHash}'.",
                Locale: translation.Locale));
        }

        foreach (var sourceKey in source.Messages.Keys.Order(StringComparer.Ordinal))
        {
            if (!translation.Messages.ContainsKey(sourceKey))
            {
                if (!effectiveOptions.AllowSubset)
                {
                    diagnostics.Add(new LocalizationDiagnostic(
                        LocalizationDiagnosticCode.KeySetMismatch,
                        $"Translation is missing source key '{sourceKey}'.",
                        Key: sourceKey,
                        Locale: translation.Locale));
                }

                continue;
            }

            if (source.TryGetTemplate(sourceKey, out var sourceTemplate)
                && translation.TryGetTemplate(sourceKey, out var translationTemplate))
            {
                ValidateSignatures(
                    sourceKey,
                    translation.Locale,
                    sourceTemplate.Signature,
                    translationTemplate.Signature,
                    diagnostics);
            }
        }

        foreach (var translationKey in translation.Messages.Keys.Order(StringComparer.Ordinal))
        {
            if (!source.Messages.ContainsKey(translationKey))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.KeySetMismatch,
                    $"Translation contains key '{translationKey}' that is not in the source catalog.",
                    Key: translationKey,
                    Locale: translation.Locale));
            }
        }

        return diagnostics.Count == 0 ? LocalizationValidationResult.Success : new LocalizationValidationResult(diagnostics);
    }

    private static void ValidateCatalogCore(
        LocalizationCatalog catalog,
        LocalizationLimits limits,
        List<LocalizationDiagnostic> diagnostics)
    {
        if (!LocalizationLocale.TryNormalize(catalog.Locale, out _))
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidLocale,
                $"Catalog locale '{catalog.Locale}' is not valid.",
                Locale: catalog.Locale));
        }

        if (!LocalizationLocale.TryNormalize(catalog.SourceLocale, out _))
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidLocale,
                $"Catalog sourceLocale '{catalog.SourceLocale}' is not valid.",
                Locale: catalog.SourceLocale));
        }

        if (catalog.Messages.Count > limits.MaxMessages)
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.TooManyMessages,
                $"Catalog has {catalog.Messages.Count} messages; the limit is {limits.MaxMessages}.",
                Locale: catalog.Locale));
        }

        foreach (var pair in catalog.Messages)
        {
            LocalizationRules.ValidateKey(pair.Key, limits, diagnostics);
            MessageParser.TryParse(pair.Value, limits, pair.Key, diagnostics, out _);
        }

        LocalizationRules.TryNormalizeProvenance(
            catalog.Provenance,
            limits,
            diagnostics,
            catalog.Locale,
            out _);
    }

    private static void ValidateSignatures(
        string key,
        string locale,
        MessageSignature source,
        MessageSignature translation,
        List<LocalizationDiagnostic> diagnostics)
    {
        foreach (var pair in source.Arguments)
        {
            var name = pair.Key;
            if (!translation.Arguments.TryGetValue(name, out var translatedArgument))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.ArgumentMismatch,
                    $"Translation for key '{key}' is missing argument '{name}'.",
                    Key: key,
                    Argument: name,
                    Locale: locale));
                continue;
            }

            var sourceArgument = pair.Value;
            if (sourceArgument.HasSimple != translatedArgument.HasSimple
                || sourceArgument.HasPlural != translatedArgument.HasPlural
                || sourceArgument.HasSelectOrdinal != translatedArgument.HasSelectOrdinal
                || sourceArgument.HasSelect != translatedArgument.HasSelect
                || sourceArgument.HasNumber != translatedArgument.HasNumber
                || sourceArgument.HasDate != translatedArgument.HasDate
                || sourceArgument.HasTime != translatedArgument.HasTime
                || sourceArgument.HasList != translatedArgument.HasList)
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.ArgumentKindMismatch,
                    $"Argument '{name}' in key '{key}' has a different placeholder/plural/selectordinal/select/format kind than the source.",
                    Key: key,
                    Argument: name,
                    Locale: locale));
            }

            if (sourceArgument.HasSelect
                && translatedArgument.HasSelect
                && !sourceArgument.SelectOptions.AsSpan().SequenceEqual(translatedArgument.SelectOptions))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.SelectOptionMismatch,
                    $"Argument '{name}' in key '{key}' does not define the same select options as the source.",
                    Key: key,
                    Argument: name,
                    Locale: locale));
            }

            if (sourceArgument.HasPlural
                && translatedArgument.HasPlural
                && !sourceArgument.ExplicitPluralSelectors.AsSpan().SequenceEqual(translatedArgument.ExplicitPluralSelectors))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.PluralOptionMismatch,
                    $"Argument '{name}' in key '{key}' does not define the same explicit plural '=N' branches as the source.",
                    Key: key,
                    Argument: name,
                    Locale: locale));
            }

            if (sourceArgument.HasSelectOrdinal
                && translatedArgument.HasSelectOrdinal
                && !sourceArgument.ExplicitOrdinalSelectors.AsSpan().SequenceEqual(translatedArgument.ExplicitOrdinalSelectors))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.PluralOptionMismatch,
                    $"Argument '{name}' in key '{key}' does not define the same explicit selectordinal '=N' branches as the source.",
                    Key: key,
                    Argument: name,
                    Locale: locale));
            }

            if (sourceArgument.HasNumber
                && translatedArgument.HasNumber
                && !sourceArgument.NumberStyles.AsSpan().SequenceEqual(translatedArgument.NumberStyles))
            {
                ReportStyleMismatch(name, key, locale, "number", diagnostics);
            }

            if (sourceArgument.HasDate
                && translatedArgument.HasDate
                && !sourceArgument.DateStyles.AsSpan().SequenceEqual(translatedArgument.DateStyles))
            {
                ReportStyleMismatch(name, key, locale, "date", diagnostics);
            }

            if (sourceArgument.HasTime
                && translatedArgument.HasTime
                && !sourceArgument.TimeStyles.AsSpan().SequenceEqual(translatedArgument.TimeStyles))
            {
                ReportStyleMismatch(name, key, locale, "time", diagnostics);
            }

            if (sourceArgument.HasList
                && translatedArgument.HasList
                && !sourceArgument.ListStyles.AsSpan().SequenceEqual(translatedArgument.ListStyles))
            {
                ReportStyleMismatch(name, key, locale, "list", diagnostics);
            }
        }

        foreach (var name in translation.Arguments.Keys)
        {
            if (!source.Arguments.ContainsKey(name))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.ArgumentMismatch,
                    $"Translation for key '{key}' defines argument '{name}' that is not in the source message.",
                    Key: key,
                    Argument: name,
                    Locale: locale));
            }
        }
    }

    private static void ReportStyleMismatch(
        string name,
        string key,
        string locale,
        string formatKind,
        List<LocalizationDiagnostic> diagnostics)
    {
        diagnostics.Add(new LocalizationDiagnostic(
            LocalizationDiagnosticCode.ArgumentStyleMismatch,
            $"Argument '{name}' in key '{key}' does not use the same {formatKind} formatting styles as the source.",
            Key: key,
            Argument: name,
            Locale: locale));
    }
}
