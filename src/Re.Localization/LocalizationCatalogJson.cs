using System.Buffers;
using System.Collections.ObjectModel;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Re.Localization;

/// <summary>Reads and writes catalog format version 1 as data-only JSON. Parsing uses
/// <see cref="JsonDocument"/> manually and serialization uses <see cref="Utf8JsonWriter"/>
/// manually, so the library has no reflection-based serializer dependency and stays AOT-safe.
/// Unknown fields, duplicate keys, wrong value kinds and all limit violations fail closed.
/// The v1 object fields are <c>format</c> (required, integer 1), <c>messages</c> (required,
/// object of key to ICU text), <c>locale</c> (optional, defaults to <c>sourceLocale</c>),
/// <c>sourceLocale</c> (optional, defaults to <c>en</c>) and <c>provenance</c> (optional object
/// with required <c>kind</c> and optional <c>provider</c>, <c>model</c>, <c>version</c> and
/// <c>sourceHash</c>). Compact canonical output (<see cref="SerializeUtf8"/>) is used for hashing
/// and signing; deterministic pretty output (<see cref="SerializePrettyUtf8"/>,
/// <see cref="WritePrettyFile"/>) is intended for human-edited files and parses to the same
/// content and <see cref="LocalizationCatalog.ContentHash"/>.</summary>
public static class LocalizationCatalogJson
{
    private const int MaxJsonDepth = 16;

    /// <summary>Parses a UTF-16 JSON string as a catalog. Malformed JSON, BOM-prefixed input,
    /// unpaired UTF-16 surrogates and invalid escape sequences return
    /// <see cref="LocalizationDiagnosticCode.InvalidJson"/> instead of throwing.</summary>
    public static LocalizationCatalogResult Parse(string json, LocalizationLimits? limits = null)
    {
        var effectiveLimits = limits ?? LocalizationLimits.Default;
        if (json is null)
        {
            return Failure(LocalizationDiagnosticCode.InvalidJson, "Catalog JSON must not be null.");
        }

        if (json.Length > 0 && json[0] == '\uFEFF')
        {
            return Failure(
                LocalizationDiagnosticCode.InvalidJson,
                "Catalog JSON must not start with a byte order mark.");
        }

        if (LocalizationRules.ContainsUnpairedSurrogate(json))
        {
            return Failure(
                LocalizationDiagnosticCode.InvalidJson,
                "Catalog JSON is not valid UTF-16: it contains an unpaired surrogate.");
        }

        if (Encoding.UTF8.GetByteCount(json) > effectiveLimits.MaxJsonBytes)
        {
            return Failure(
                LocalizationDiagnosticCode.JsonTooLarge,
                $"Catalog JSON exceeds the limit of {effectiveLimits.MaxJsonBytes} UTF-8 bytes.");
        }

        try
        {
            using var document = JsonDocument.Parse(json, CreateParserOptions());
            return ParseRoot(document.RootElement, effectiveLimits);
        }
        catch (JsonException exception)
        {
            return InvalidJson(exception);
        }
        catch (InvalidOperationException exception)
        {
            return InvalidJson(exception);
        }
        catch (ArgumentException exception)
        {
            return InvalidJson(exception);
        }
    }

    /// <summary>Parses UTF-8 JSON bytes as a catalog. Malformed UTF-8, BOM-prefixed input,
    /// invalid escape sequences and unsupported Unicode scalar values return
    /// <see cref="LocalizationDiagnosticCode.InvalidJson"/> instead of throwing.</summary>
    public static LocalizationCatalogResult ParseUtf8(
        ReadOnlyMemory<byte> utf8Json,
        LocalizationLimits? limits = null)
    {
        var effectiveLimits = limits ?? LocalizationLimits.Default;
        if (utf8Json.Length > effectiveLimits.MaxJsonBytes)
        {
            return Failure(
                LocalizationDiagnosticCode.JsonTooLarge,
                $"Catalog JSON is {utf8Json.Length} bytes; the limit is {effectiveLimits.MaxJsonBytes} bytes.");
        }

        var utf8 = utf8Json.Span;
        if (!Utf8.IsValid(utf8))
        {
            return Failure(
                LocalizationDiagnosticCode.InvalidJson,
                "Catalog JSON is not valid UTF-8.");
        }

        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
        {
            return Failure(
                LocalizationDiagnosticCode.InvalidJson,
                "Catalog JSON must not start with a byte order mark.");
        }

        try
        {
            using var document = JsonDocument.Parse(utf8Json, CreateParserOptions());
            return ParseRoot(document.RootElement, effectiveLimits);
        }
        catch (JsonException exception)
        {
            return InvalidJson(exception);
        }
        catch (InvalidOperationException exception)
        {
            return InvalidJson(exception);
        }
        catch (ArgumentException exception)
        {
            return InvalidJson(exception);
        }
    }

    /// <summary>Writes a catalog as canonical JSON: fixed property order, entries sorted by key
    /// in ordinal order, no insignificant whitespace and deterministic string escaping. This is
    /// the compact form used for hashing and signing.</summary>
    public static string Serialize(LocalizationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return Encoding.UTF8.GetString(SerializeUtf8(catalog));
    }

    /// <summary>Writes a catalog as canonical UTF-8 JSON bytes: fixed property order, entries
    /// sorted by key in ordinal order, no insignificant whitespace and no trailing newline.</summary>
    public static byte[] SerializeUtf8(LocalizationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, CreateWriterOptions()))
        {
            WriteCatalog(writer, catalog);
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes a catalog as deterministic pretty-printed JSON for human-edited files:
    /// fixed property order, entries sorted by key in ordinal order, two-space indentation, LF
    /// line endings and one trailing LF. Pretty and compact forms parse to the same content and
    /// <see cref="LocalizationCatalog.ContentHash"/>; hashing and signing should keep using
    /// <see cref="SerializeUtf8"/>.</summary>
    public static string SerializePretty(LocalizationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return Encoding.UTF8.GetString(SerializePrettyUtf8(catalog));
    }

    /// <summary>Writes a catalog as deterministic pretty-printed UTF-8 JSON bytes for files:
    /// fixed property order, sorted entries, two-space indentation, LF line endings, no BOM and
    /// one trailing LF.</summary>
    public static byte[] SerializePrettyUtf8(LocalizationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, CreatePrettyWriterOptions()))
        {
            WriteCatalog(writer, catalog);
        }

        buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes a catalog as a deterministic pretty-printed UTF-8 file without a BOM and
    /// with LF line endings and one trailing LF. The file parses back to the same content and
    /// <see cref="LocalizationCatalog.ContentHash"/> as the compact canonical form.</summary>
    public static void WritePrettyFile(string path, LocalizationCatalog catalog)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(catalog);
        File.WriteAllBytes(path, SerializePrettyUtf8(catalog));
    }

    internal static string ComputeContentHash(
        string locale,
        string sourceLocale,
        IReadOnlyDictionary<string, string> messages)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, CreateWriterOptions()))
        {
            writer.WriteStartObject();
            WriteContentProperties(writer, locale, sourceLocale, messages);
            writer.WriteEndObject();
        }

        return LocalizationHash.Compute(buffer.WrittenSpan);
    }

    internal static string ProvenanceKindToJson(TranslationProvenanceKind kind) => kind switch
    {
        TranslationProvenanceKind.Human => "human",
        TranslationProvenanceKind.MachineProvisional => "machine-provisional",
        TranslationProvenanceKind.MachineReviewed => "machine-reviewed",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown provenance kind."),
    };

    private static LocalizationCatalogResult ParseRoot(JsonElement root, LocalizationLimits limits)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Failure(
                LocalizationDiagnosticCode.InvalidJson,
                "Catalog root must be a JSON object.");
        }

        var diagnostics = new List<LocalizationDiagnostic>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var hasFormat = false;
        var hasMessages = false;
        JsonElement? messagesElement = null;
        JsonElement? provenanceElement = null;
        string? localeRaw = null;
        string? sourceLocaleRaw = null;

        foreach (var property in root.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.DuplicateJsonKey,
                    $"Catalog object contains field '{property.Name}' more than once."));
                return LocalizationCatalogResult.Failure(diagnostics);
            }

            switch (property.Name)
            {
                case "format":
                    hasFormat = true;
                    if (property.Value.ValueKind != JsonValueKind.Number
                        || !property.Value.TryGetInt32(out var format)
                        || format != LocalizationCatalog.FormatVersion)
                    {
                        diagnostics.Add(new LocalizationDiagnostic(
                            LocalizationDiagnosticCode.UnsupportedFormat,
                            $"Catalog format must be the integer {LocalizationCatalog.FormatVersion}."));
                    }

                    break;
                case "locale":
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        diagnostics.Add(new LocalizationDiagnostic(
                            LocalizationDiagnosticCode.InvalidLocale,
                            "Catalog field 'locale' must be a string."));
                    }
                    else
                    {
                        localeRaw = property.Value.GetString();
                    }

                    break;
                case "sourceLocale":
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        diagnostics.Add(new LocalizationDiagnostic(
                            LocalizationDiagnosticCode.InvalidLocale,
                            "Catalog field 'sourceLocale' must be a string."));
                    }
                    else
                    {
                        sourceLocaleRaw = property.Value.GetString();
                    }

                    break;
                case "messages":
                    hasMessages = true;
                    if (property.Value.ValueKind != JsonValueKind.Object)
                    {
                        diagnostics.Add(new LocalizationDiagnostic(
                            LocalizationDiagnosticCode.InvalidJson,
                            "Catalog field 'messages' must be a JSON object."));
                    }
                    else
                    {
                        messagesElement = property.Value;
                    }

                    break;
                case "provenance":
                    if (property.Value.ValueKind != JsonValueKind.Object)
                    {
                        diagnostics.Add(new LocalizationDiagnostic(
                            LocalizationDiagnosticCode.InvalidProvenance,
                            "Catalog field 'provenance' must be a JSON object."));
                    }
                    else
                    {
                        provenanceElement = property.Value;
                    }

                    break;
                default:
                    diagnostics.Add(new LocalizationDiagnostic(
                        LocalizationDiagnosticCode.UnknownField,
                        $"Unknown catalog field '{property.Name}'."));
                    return LocalizationCatalogResult.Failure(diagnostics);
            }
        }

        if (!hasFormat)
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.MissingField,
                "Catalog requires a 'format' field."));
        }

        if (!hasMessages)
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.MissingField,
                "Catalog requires a 'messages' field."));
        }

        if (diagnostics.Count > 0)
        {
            return LocalizationCatalogResult.Failure(diagnostics);
        }

        sourceLocaleRaw ??= LocalizationLocale.DefaultSourceLocale;
        if (!LocalizationLocale.TryNormalize(sourceLocaleRaw, out var sourceLocale))
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidLocale,
                $"Source locale '{sourceLocaleRaw}' is not a valid locale tag.",
                Locale: sourceLocaleRaw));
            return LocalizationCatalogResult.Failure(diagnostics);
        }

        localeRaw ??= sourceLocale;
        if (!LocalizationLocale.TryNormalize(localeRaw, out var locale))
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidLocale,
                $"Locale '{localeRaw}' is not a valid locale tag.",
                Locale: localeRaw));
            return LocalizationCatalogResult.Failure(diagnostics);
        }

        TranslationProvenance? provenance = null;
        if (provenanceElement is { } provenanceValue)
        {
            if (!TryParseProvenance(provenanceValue, limits, locale, diagnostics, out provenance))
            {
                return LocalizationCatalogResult.Failure(diagnostics);
            }
        }

        if (!TryParseMessages(messagesElement!.Value, limits, diagnostics, out var messages, out var templates))
        {
            return LocalizationCatalogResult.Failure(diagnostics);
        }

        var contentHash = ComputeContentHash(locale, sourceLocale, messages);
        if (string.Equals(locale, sourceLocale, StringComparison.Ordinal)
            && provenance?.SourceHash is { } declaredHash
            && !string.Equals(declaredHash, contentHash, StringComparison.Ordinal))
        {
            return LocalizationCatalogResult.Failure(
            [
                new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.SourceHashMismatch,
                    $"Source catalog declares source hash '{declaredHash}' but its content hash is '{contentHash}'.",
                    Locale: locale),
            ]);
        }

        var catalog = new LocalizationCatalog(
            locale,
            sourceLocale,
            messages,
            templates,
            provenance,
            contentHash);
        return LocalizationCatalogResult.Success(catalog);
    }

    private static bool TryParseMessages(
        JsonElement messagesElement,
        LocalizationLimits limits,
        List<LocalizationDiagnostic> diagnostics,
        out IReadOnlyDictionary<string, string> messages,
        out IReadOnlyDictionary<string, MessageTemplate> templates)
    {
        var normalizedMessages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var parsedTemplates = new Dictionary<string, MessageTemplate>(StringComparer.Ordinal);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        var failed = false;
        var duplicateReported = false;

        foreach (var property in messagesElement.EnumerateObject())
        {
            count++;
            if (count > limits.MaxMessages)
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.TooManyMessages,
                    $"Catalog contains more than {limits.MaxMessages} messages."));
                failed = true;
                break;
            }

            if (!seenKeys.Add(property.Name))
            {
                if (!duplicateReported)
                {
                    diagnostics.Add(new LocalizationDiagnostic(
                        LocalizationDiagnosticCode.DuplicateJsonKey,
                        $"Message key '{property.Name}' appears more than once.",
                        Key: property.Name));
                    duplicateReported = true;
                }

                failed = true;
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidMessage,
                    "Message value must be a string.",
                    Key: property.Name));
                failed = true;
                continue;
            }

            if (!LocalizationRules.ValidateKey(property.Name, limits, diagnostics))
            {
                failed = true;
                continue;
            }

            var text = property.Value.GetString()!;
            if (!MessageParser.TryParse(text, limits, property.Name, diagnostics, out var template))
            {
                failed = true;
                continue;
            }

            normalizedMessages.Add(property.Name, text);
            parsedTemplates.Add(property.Name, template);
        }

        if (failed)
        {
            messages = new ReadOnlyDictionary<string, string>(new SortedDictionary<string, string>(StringComparer.Ordinal));
            templates = new ReadOnlyDictionary<string, MessageTemplate>(new Dictionary<string, MessageTemplate>(StringComparer.Ordinal));
            return false;
        }

        messages = new ReadOnlyDictionary<string, string>(normalizedMessages);
        templates = new ReadOnlyDictionary<string, MessageTemplate>(parsedTemplates);
        return true;
    }

    private static bool TryParseProvenance(
        JsonElement provenanceElement,
        LocalizationLimits limits,
        string locale,
        List<LocalizationDiagnostic> diagnostics,
        out TranslationProvenance? provenance)
    {
        provenance = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? kindRaw = null;
        string? provider = null;
        string? model = null;
        string? version = null;
        string? sourceHash = null;
        var hasKind = false;
        var failed = false;

        foreach (var property in provenanceElement.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.DuplicateJsonKey,
                    $"Provenance object contains field '{property.Name}' more than once.",
                    Locale: locale));
                return false;
            }

            if (property.Name is not ("kind" or "provider" or "model" or "version" or "sourceHash"))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.UnknownField,
                    $"Unknown provenance field '{property.Name}'.",
                    Locale: locale));
                return false;
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidProvenance,
                    $"Provenance field '{property.Name}' must be a string.",
                    Locale: locale));
                failed = true;
                continue;
            }

            var value = property.Value.GetString()!;
            switch (property.Name)
            {
                case "kind":
                    hasKind = true;
                    kindRaw = value;
                    break;
                case "provider":
                    provider = value;
                    break;
                case "model":
                    model = value;
                    break;
                case "version":
                    version = value;
                    break;
                case "sourceHash":
                    sourceHash = value;
                    break;
            }
        }

        if (!hasKind)
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.MissingField,
                "Provenance requires a 'kind' field.",
                Locale: locale));
            return false;
        }

        if (failed)
        {
            return false;
        }

        TranslationProvenanceKind kind;
        switch (kindRaw)
        {
            case "human":
                kind = TranslationProvenanceKind.Human;
                break;
            case "machine-provisional":
                kind = TranslationProvenanceKind.MachineProvisional;
                break;
            case "machine-reviewed":
                kind = TranslationProvenanceKind.MachineReviewed;
                break;
            default:
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidProvenance,
                    $"Unknown provenance kind '{kindRaw}'.",
                    Locale: locale));
                return false;
        }

        var raw = new TranslationProvenance(kind, provider, model, version, sourceHash);
        if (!LocalizationRules.TryNormalizeProvenance(
                raw,
                limits,
                diagnostics,
                locale,
                out var normalized))
        {
            return false;
        }

        provenance = normalized;
        return true;
    }

    private static void WriteCatalog(Utf8JsonWriter writer, LocalizationCatalog catalog)
    {
        writer.WriteStartObject();
        WriteContentProperties(writer, catalog.Locale, catalog.SourceLocale, catalog.Messages);
        if (catalog.Provenance is not null)
        {
            WriteProvenance(writer, catalog.Provenance);
        }

        writer.WriteEndObject();
    }

    private static void WriteContentProperties(
        Utf8JsonWriter writer,
        string locale,
        string sourceLocale,
        IReadOnlyDictionary<string, string> messages)
    {
        writer.WriteNumber("format", LocalizationCatalog.FormatVersion);
        writer.WriteString("locale", locale);
        writer.WriteString("sourceLocale", sourceLocale);
        writer.WriteStartObject("messages");
        var keys = new List<string>(messages.Keys);
        keys.Sort(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            writer.WriteString(key, messages[key]);
        }

        writer.WriteEndObject();
    }

    private static void WriteProvenance(Utf8JsonWriter writer, TranslationProvenance provenance)
    {
        writer.WriteStartObject("provenance");
        writer.WriteString("kind", ProvenanceKindToJson(provenance.Kind));
        if (provenance.Provider is not null)
        {
            writer.WriteString("provider", provenance.Provider);
        }

        if (provenance.Model is not null)
        {
            writer.WriteString("model", provenance.Model);
        }

        if (provenance.Version is not null)
        {
            writer.WriteString("version", provenance.Version);
        }

        if (provenance.SourceHash is not null)
        {
            writer.WriteString("sourceHash", provenance.SourceHash);
        }

        writer.WriteEndObject();
    }

    private static JsonDocumentOptions CreateParserOptions() => new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = MaxJsonDepth,
    };

    private static JsonWriterOptions CreateWriterOptions() => new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static JsonWriterOptions CreatePrettyWriterOptions() => new()
    {
        Indented = true,
        IndentCharacter = ' ',
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static LocalizationCatalogResult InvalidJson(Exception exception) =>
        Failure(
            LocalizationDiagnosticCode.InvalidJson,
            $"Catalog is not valid JSON: {exception.Message}");

    private static LocalizationCatalogResult Failure(LocalizationDiagnosticCode code, string message) =>
        LocalizationCatalogResult.Failure([new LocalizationDiagnostic(code, message)]);
}
