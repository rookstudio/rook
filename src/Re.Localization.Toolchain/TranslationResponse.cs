using System.Buffers;
using System.Collections.ObjectModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Offline provider response document: translated ICU templates for one target locale
/// keyed to one canonical source catalog hash, with the provider, model and version that produced
/// them. Parse accepts canonical or pretty JSON and fails closed on unknown fields, duplicate
/// keys, invalid locales/keys, invalid source hashes, bad metadata or bounded-size violations.
/// </summary>
/// <param name="Locale">The normalized target locale.</param>
/// <param name="SourceLocale">The normalized source locale.</param>
/// <param name="SourceHash">The canonical source catalog content hash the translations target.</param>
/// <param name="Provider">The offline provider identifier.</param>
/// <param name="Model">The provider model identifier.</param>
/// <param name="Version">The provider model or pipeline version.</param>
/// <param name="Translations">Translated ICU templates keyed by source message key.</param>
public sealed record TranslationResponse(
    string Locale,
    string SourceLocale,
    string SourceHash,
    string Provider,
    string Model,
    string Version,
    IReadOnlyDictionary<string, string> Translations)
{
    /// <summary>The offline response document format version.</summary>
    public const int FormatVersion = 1;

    private static readonly HashSet<string> AllowedFields = new(StringComparer.Ordinal)
    {
        "format",
        "locale",
        "sourceLocale",
        "sourceHash",
        "provider",
        "model",
        "version",
        "translations",
    };

    /// <summary>Parses a UTF-8 offline provider response document.</summary>
    public static ToolchainResult<TranslationResponse> ParseUtf8(
        ReadOnlyMemory<byte> utf8Json,
        ToolchainLimits? limits = null)
    {
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);
        using var document = OfflineJson.ParseDocument(
            utf8Json,
            effective,
            "Translation response",
            diagnostics,
            ToolchainDiagnosticCode.InvalidResponse);
        if (document is null)
        {
            return ToolchainResult<TranslationResponse>.Failure(diagnostics.ToList());
        }

        TranslationResponse? response;
        try
        {
            response = ParseRoot(document.RootElement, effective, diagnostics);
        }
        catch (Exception exception) when (OfflineJson.IsDecodeFailure(exception))
        {
            OfflineJson.AddDecodeFailure(
                "Translation response",
                diagnostics,
                ToolchainDiagnosticCode.InvalidResponse);
            response = null;
        }

        if (response is null || diagnostics.HasDiagnostics)
        {
            return ToolchainResult<TranslationResponse>.Failure(diagnostics.ToList());
        }

        return ToolchainResult<TranslationResponse>.Success(response);
    }

    /// <summary>Serializes the response as deterministic canonical UTF-8 JSON with fixed field
    /// order and translations sorted by key.</summary>
    public static byte[] SerializeUtf8(TranslationResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Translations is null)
        {
            throw new ArgumentException("Translation response translations must not be null.", nameof(response));
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, CreateWriterOptions()))
        {
            writer.WriteStartObject();
            writer.WriteNumber("format", FormatVersion);
            writer.WriteString("locale", response.Locale);
            writer.WriteString("sourceLocale", response.SourceLocale);
            writer.WriteString("sourceHash", response.SourceHash);
            writer.WriteString("provider", response.Provider);
            writer.WriteString("model", response.Model);
            writer.WriteString("version", response.Version);
            writer.WriteStartObject("translations");
            foreach (var key in response.Translations.Keys.Order(StringComparer.Ordinal))
            {
                writer.WriteString(key, response.Translations[key]);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    internal static JsonWriterOptions CreateWriterOptions() => new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static TranslationResponse? ParseRoot(
        JsonElement root,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        if (!OfflineJson.ReadObjectFields(
                root,
                AllowedFields,
                "Translation response",
                diagnostics,
                ToolchainDiagnosticCode.InvalidResponse,
                out var fields))
        {
            return null;
        }

        if (!OfflineJson.TryReadFormat(
                fields,
                "Translation response",
                diagnostics,
                ToolchainDiagnosticCode.InvalidResponse))
        {
            return null;
        }

        if (!OfflineJson.TryReadRequiredString(fields, "locale", "Translation response", diagnostics, ToolchainDiagnosticCode.InvalidResponse, out var localeRaw)
            || !OfflineJson.TryReadRequiredString(fields, "sourceLocale", "Translation response", diagnostics, ToolchainDiagnosticCode.InvalidResponse, out var sourceLocaleRaw)
            || !OfflineJson.TryReadRequiredString(fields, "sourceHash", "Translation response", diagnostics, ToolchainDiagnosticCode.InvalidResponse, out var sourceHashRaw)
            || !OfflineJson.TryReadRequiredString(fields, "provider", "Translation response", diagnostics, ToolchainDiagnosticCode.InvalidResponse, out var providerRaw)
            || !OfflineJson.TryReadRequiredString(fields, "model", "Translation response", diagnostics, ToolchainDiagnosticCode.InvalidResponse, out var modelRaw)
            || !OfflineJson.TryReadRequiredString(fields, "version", "Translation response", diagnostics, ToolchainDiagnosticCode.InvalidResponse, out var versionRaw))
        {
            return null;
        }

        if (!fields.TryGetValue("translations", out var translationsElement))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidResponse,
                "Translation response requires a 'translations' field.");
            return null;
        }

        var valid = true;
        valid &= OfflineJson.TryNormalizeLocale(localeRaw, "locale", "Translation response", diagnostics, out var locale);
        valid &= OfflineJson.TryNormalizeLocale(sourceLocaleRaw, "sourceLocale", "Translation response", diagnostics, out var sourceLocale);
        valid &= OfflineJson.TryValidateSourceHash(sourceHashRaw, "Translation response", diagnostics, out var sourceHash);
        valid &= OfflineJson.ValidateProviderMetadata(providerRaw, modelRaw, versionRaw, limits, diagnostics);
        valid &= OfflineJson.TryReadMessages(
            translationsElement,
            limits,
            "Translation response",
            diagnostics,
            ToolchainDiagnosticCode.InvalidResponse,
            out var translations);
        if (!valid)
        {
            return null;
        }

        return new TranslationResponse(
            locale!,
            sourceLocale!,
            sourceHash!,
            providerRaw!,
            modelRaw!,
            versionRaw!,
            translations);
    }
}

/// <summary>Concrete offline provider backed by a parsed <see cref="TranslationResponse"/>.
/// It rejects requests for another target locale, source locale or source hash and returns the
/// response translations for the translation pipeline to validate.</summary>
public sealed class TranslationResponseProvider : ITranslationProvider
{
    private readonly TranslationResponse _response;

    /// <summary>Creates a provider over a parsed or programmatically constructed response.</summary>
    public TranslationResponseProvider(TranslationResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        _response = response;
    }

    /// <inheritdoc />
    public string Provider => _response.Provider;

    /// <inheritdoc />
    public string Model => _response.Model;

    /// <inheritdoc />
    public string Version => _response.Version;

    /// <inheritdoc />
    public bool IsTestOnly => ProviderPolicy.IsTestOnly(_response.Provider);

    /// <inheritdoc />
    public TranslationProviderResult Translate(
        TranslationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var effective = request.Limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);
        if (!string.Equals(request.TargetLocale, _response.Locale, StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidLocale,
                $"Response locale '{_response.Locale}' does not match requested target locale '{request.TargetLocale}'.",
                locale: _response.Locale);
        }

        if (!string.Equals(request.SourceLocale, _response.SourceLocale, StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.SourceLocaleMismatch,
                $"Response sourceLocale '{_response.SourceLocale}' does not match requested source locale '{request.SourceLocale}'.",
                locale: _response.Locale);
        }

        if (!string.Equals(request.SourceHash, _response.SourceHash, StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.StaleSourceHash,
                $"Response source hash '{_response.SourceHash}' does not match requested source hash '{request.SourceHash}'.",
                locale: _response.Locale);
        }

        if (diagnostics.HasDiagnostics)
        {
            return TranslationProviderResult.Failure(diagnostics.ToList());
        }

        cancellationToken.ThrowIfCancellationRequested();
        return TranslationProviderResult.Success(_response.Translations);
    }
}
