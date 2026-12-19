using System.Collections.ObjectModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Re.Localization.Toolchain.Internal;

internal static class OfflineJson
{
    internal const int MaxDepth = 16;

    internal static bool IsDecodeFailure(Exception exception) =>
        exception is InvalidOperationException or ArgumentException or JsonException;

    internal static void AddDecodeFailure(
        string label,
        DiagnosticBag diagnostics,
        ToolchainDiagnosticCode errorCode) =>
        diagnostics.Add(errorCode, $"{label} contains invalid Unicode string data.");

    internal static bool ContainsUnpairedSurrogate(string? value)
    {
        if (value is null)
        {
            return false;
        }

        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1]))
                {
                    return true;
                }

                index++;
            }
            else if (char.IsLowSurrogate(character))
            {
                return true;
            }
        }

        return false;
    }

    internal static JsonDocument? ParseDocument(
        ReadOnlyMemory<byte> utf8,
        ToolchainLimits limits,
        string label,
        DiagnosticBag diagnostics,
        ToolchainDiagnosticCode errorCode)
    {
        var maxBytes = limits.EffectiveLocalization.MaxJsonBytes;
        if (utf8.Length > maxBytes)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.LimitExceeded,
                $"{label} is {utf8.Length} bytes; the limit is {maxBytes} bytes.");
            return null;
        }

        var span = utf8.Span;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            diagnostics.Add(errorCode, $"{label} must not start with a byte order mark.");
            return null;
        }

        if (!Utf8.IsValid(span))
        {
            diagnostics.Add(errorCode, $"{label} is not valid UTF-8.");
            return null;
        }

        try
        {
            return JsonDocument.Parse(
                utf8,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = MaxDepth,
                });
        }
        catch (JsonException exception)
        {
            diagnostics.Add(errorCode, $"{label} is not valid JSON: {exception.Message}");
            return null;
        }
        catch (ArgumentException exception)
        {
            diagnostics.Add(errorCode, $"{label} is not valid JSON: {exception.Message}");
            return null;
        }
        catch (InvalidOperationException exception)
        {
            diagnostics.Add(errorCode, $"{label} is not valid JSON: {exception.Message}");
            return null;
        }
    }

    internal static bool ReadObjectFields(
        JsonElement element,
        HashSet<string> allowedFields,
        string label,
        DiagnosticBag diagnostics,
        ToolchainDiagnosticCode errorCode,
        out Dictionary<string, JsonElement> fields)
    {
        fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(errorCode, $"{label} must be a JSON object.");
            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            var name = property.Name;
            if (ContainsUnpairedSurrogate(name))
            {
                diagnostics.Add(errorCode, $"{label} contains an invalid Unicode property name.");
                return false;
            }

            if (!fields.TryAdd(name, property.Value))
            {
                diagnostics.Add(
                    errorCode,
                    $"{label} contains field '{name}' more than once.");
                return false;
            }

            if (!allowedFields.Contains(name))
            {
                diagnostics.Add(
                    errorCode,
                    $"{label} contains unknown field '{name}'.");
                return false;
            }
        }

        return true;
    }

    internal static bool TryReadFormat(
        IReadOnlyDictionary<string, JsonElement> fields,
        string label,
        DiagnosticBag diagnostics,
        ToolchainDiagnosticCode errorCode)
    {
        if (!fields.TryGetValue("format", out var element))
        {
            diagnostics.Add(errorCode, $"{label} requires a 'format' field.");
            return false;
        }

        if (element.ValueKind != JsonValueKind.Number
            || !element.TryGetInt32(out var format)
            || format != 1)
        {
            diagnostics.Add(errorCode, $"{label} format must be the integer 1.");
            return false;
        }

        return true;
    }

    internal static bool TryReadRequiredString(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        string label,
        DiagnosticBag diagnostics,
        ToolchainDiagnosticCode errorCode,
        out string? value)
    {
        value = null;
        if (!fields.TryGetValue(name, out var element))
        {
            diagnostics.Add(errorCode, $"{label} requires a '{name}' field.");
            return false;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            diagnostics.Add(errorCode, $"{label} field '{name}' must be a string.");
            return false;
        }

        value = element.GetString();
        if (value is null || ContainsUnpairedSurrogate(value))
        {
            diagnostics.Add(
                errorCode,
                value is null
                    ? $"{label} field '{name}' must be a string."
                    : $"{label} field '{name}' contains invalid Unicode string data.");
            value = null;
            return false;
        }

        return true;
    }

    internal static bool TryReadOptionalString(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        string label,
        DiagnosticBag diagnostics,
        ToolchainDiagnosticCode errorCode,
        out string? value)
    {
        value = null;
        if (!fields.TryGetValue(name, out var element))
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            diagnostics.Add(errorCode, $"{label} field '{name}' must be a string.");
            return false;
        }

        value = element.GetString();
        if (ContainsUnpairedSurrogate(value))
        {
            diagnostics.Add(
                errorCode,
                $"{label} field '{name}' contains invalid Unicode string data.");
            value = null;
            return false;
        }

        return true;
    }

    internal static bool TryNormalizeLocale(
        string? raw,
        string field,
        string label,
        DiagnosticBag diagnostics,
        out string? normalized)
    {
        if (!LocalizationLocale.TryNormalize(raw, out normalized))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidLocale,
                $"{label} field '{field}' value '{raw}' is not a valid locale tag.",
                locale: raw);
            return false;
        }

        return true;
    }

    internal static bool TryValidateSourceHash(
        string? raw,
        string label,
        DiagnosticBag diagnostics,
        out string? hash)
    {
        hash = null;
        const int hexLength = 64;
        if (raw is null
            || raw.Length != 7 + hexLength
            || !raw.StartsWith("sha256:", StringComparison.Ordinal))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidSourceHash,
                $"{label} sourceHash must be in canonical 'sha256:<64 lowercase hex>' form.");
            return false;
        }

        for (var index = 7; index < raw.Length; index++)
        {
            var character = raw[index];
            if (!char.IsAsciiDigit(character) && character is not (>= 'a' and <= 'f'))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidSourceHash,
                    $"{label} sourceHash must be in canonical 'sha256:<64 lowercase hex>' form.");
                return false;
            }
        }

        hash = raw;
        return true;
    }

    internal static bool ValidateProviderMetadata(
        string? provider,
        string? model,
        string? version,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        var valid = true;
        valid &= ValidateProviderField(provider, "provider", limits, diagnostics);
        valid &= ValidateProviderField(model, "model", limits, diagnostics);
        valid &= ValidateProviderField(version, "version", limits, diagnostics);
        return valid;
    }

    private static bool ValidateProviderField(
        string? value,
        string field,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        var maxLength = limits.EffectiveLocalization.MaxProvenanceFieldLength;
        if (string.IsNullOrWhiteSpace(value))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidProvenance,
                $"Provider '{field}' must not be empty or whitespace.");
            return false;
        }

        if (value.Length > maxLength)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidProvenance,
                $"Provider '{field}' length {value.Length} exceeds the limit of {maxLength} characters.");
            return false;
        }

        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsControl(character) || character is '\u2028' or '\u2029')
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidProvenance,
                    $"Provider '{field}' contains a forbidden control character.");
                return false;
            }

            if (character is '\u200e' or '\u200f' or '\u061c'
                || character is >= '\u202a' and <= '\u202e'
                || character is >= '\u2066' and <= '\u2069')
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidProvenance,
                    $"Provider '{field}' contains a forbidden bidirectional control character.");
                return false;
            }

            if (character is '<' or '>')
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidProvenance,
                    $"Provider '{field}' contains forbidden markup characters '<' or '>'.");
                return false;
            }

            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1]))
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.InvalidProvenance,
                        $"Provider '{field}' contains an unpaired UTF-16 surrogate.");
                    return false;
                }

                index++;
            }
            else if (char.IsLowSurrogate(character))
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidProvenance,
                    $"Provider '{field}' contains an unpaired UTF-16 surrogate.");
                return false;
            }
        }

        return true;
    }

    internal static bool TryReadMessages(
        JsonElement element,
        ToolchainLimits limits,
        string label,
        DiagnosticBag diagnostics,
        ToolchainDiagnosticCode errorCode,
        out IReadOnlyDictionary<string, string> messages)
    {
        messages = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal));
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(errorCode, $"{label} messages must be a JSON object.");
            return false;
        }

        var localizationLimits = limits.EffectiveLocalization;
        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var count = 0;
        foreach (var property in element.EnumerateObject())
        {
            count++;
            if (count > localizationLimits.MaxMessages)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.LimitExceeded,
                    $"{label} contains more than {localizationLimits.MaxMessages} messages.");
                return false;
            }

            var name = property.Name;
            if (ContainsUnpairedSurrogate(name))
            {
                diagnostics.Add(
                    errorCode,
                    $"{label} contains an invalid Unicode message key.",
                    DiagnosticBag.BoundValue(name, DiagnosticBag.MaxFieldLength));
                return false;
            }

            if (property.Name.Length > localizationLimits.MaxKeyLength)
            {
                diagnostics.Add(
                    errorCode,
                    $"{label} contains a message key longer than the limit of {localizationLimits.MaxKeyLength} characters.",
                    DiagnosticBag.BoundValue(
                        property.Name,
                        Math.Min(localizationLimits.MaxKeyLength, DiagnosticBag.MaxFieldLength)));
                return false;
            }

            var keyValidation = LocalizationValidator.ValidateKey(property.Name, localizationLimits);
            if (!keyValidation.IsValid)
            {
                foreach (var diagnostic in keyValidation.Diagnostics)
                {
                    diagnostics.Add(new ToolchainDiagnostic(
                        errorCode,
                        diagnostic.Message,
                        diagnostic.Key,
                        diagnostic.Argument,
                        diagnostic.Locale,
                        diagnostic.Code));
                }

                return false;
            }

            if (sorted.ContainsKey(property.Name))
            {
                diagnostics.Add(
                    errorCode,
                    $"{label} contains message key '{property.Name}' more than once.",
                    property.Name);
                return false;
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                diagnostics.Add(
                    errorCode,
                    $"{label} message value for key '{property.Name}' must be a string.",
                    property.Name);
                return false;
            }

            var text = property.Value.GetString() ?? string.Empty;
            if (ContainsUnpairedSurrogate(text))
            {
                diagnostics.Add(
                    errorCode,
                    $"{label} message value for key '{name}' contains invalid Unicode string data.",
                    name);
                return false;
            }

            if (text.Length > localizationLimits.MaxMessageLength)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.LimitExceeded,
                    $"{label} message for key '{property.Name}' exceeds the limit of {localizationLimits.MaxMessageLength} characters.",
                    property.Name);
                return false;
            }

            sorted.Add(property.Name, text);
        }

        messages = new ReadOnlyDictionary<string, string>(sorted);
        return true;
    }

    internal static JsonWriterOptions CreateWriterOptions(bool indented) => new()
    {
        Indented = indented,
        IndentCharacter = ' ',
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static void WriteStringArray(Utf8JsonWriter writer, string name, IReadOnlyList<string> values)
    {
        writer.WriteStartArray(name);
        foreach (var value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }
}
