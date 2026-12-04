using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Re.Application.Operations;

/// <summary>Reads the machine envelope <c>rl</c> writes to standard output into the command result a
/// surface consumes. This is the one place that interprets the core's own contract: a command's
/// success is its envelope, never merely its exit code, and a refusal carries the actionable error
/// and next command the core already wrote.</summary>
internal static class CommandEnvelope
{
    /// <summary>Parses one captured invocation. <paramref name="stderr"/> is the bounded tail of the
    /// child's standard error, used both to explain non-JSON output and as the fallback error when
    /// the envelope carries no actionable field.</summary>
    public static DaemonCommandResult Parse(string stdout, string stderr, int processExitCode)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(stdout);
        }
        catch (JsonException)
        {
            var error =
                $"The launcher core did not return JSON: {Truncate($"{stdout} {stderr}".Trim(), 400)}";
            return new DaemonCommandResult(
                false,
                [],
                string.Empty,
                string.Empty,
                error,
                processExitCode,
                Diagnostics:
                [
                    new DaemonCommandDiagnostic(
                        "CORE_OUTPUT", "error", error, null, []),
                ]);
        }

        using (document)
        {
            var root = document.RootElement;
            var data = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("data", out var value)
                ? value
                : default;
            var succeeded = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("status", out var status)
                && status.ValueKind == JsonValueKind.String
                && string.Equals(status.GetString(), "success", StringComparison.OrdinalIgnoreCase)
                && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("succeeded", out var flag)
                && flag.ValueKind is JsonValueKind.True;
            var fields = ReadFields(data);
            var payload = data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("payload", out var payloadValue)
                && payloadValue.ValueKind != JsonValueKind.Null
                ? Serialize(payloadValue)
                : string.Empty;
            var error = succeeded
                ? string.Empty
                : CommandError(data, stderr) ?? "the launcher core refused the command";
            var exitCode = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("exitCode", out var code)
                && code.ValueKind == JsonValueKind.Number
                && code.TryGetInt64(out var value64)
                ? unchecked((int)value64)
                : processExitCode;
            return new DaemonCommandResult(
                succeeded,
                fields,
                payload,
                data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                    ? string.Empty
                    : Serialize(data),
                error,
                exitCode,
                StringProperty(data, "payloadType"),
                IntProperty(data, "schemaVersion"),
                ReadDiagnostics(data, fields, error, stderr, succeeded));
        }
    }

    /// <summary>Reads a string member of the data object, or empty when absent.</summary>
    private static string StringProperty(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object
        && data.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>Reads a non-negative integer member of the data object, or zero when absent.</summary>
    private static int IntProperty(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object
        && data.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : 0;

    /// <summary>The machine-readable failure detail. A core that already emits a diagnostics array
    /// is authoritative; older cores are mapped from the flat fields they do carry, so the GUI gets
    /// the same contract without every command having to change at once.</summary>
    private static IReadOnlyList<DaemonCommandDiagnostic> ReadDiagnostics(
        JsonElement data,
        IReadOnlyList<DaemonCommandField> fields,
        string error,
        string stderr,
        bool succeeded)
    {
        if (data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("diagnostics", out var diagnostics)
            && diagnostics.ValueKind == JsonValueKind.Array)
            return ReadDiagnosticArray(diagnostics);
        if (succeeded)
            return [];
        if (StructuredError(data) is { } structured)
            return [structured];

        var code = Field(fields, "Error code") ?? Field(fields, "Code") ?? "CORE_REFUSED";
        var message = Field(fields, "Error")
            ?? Field(fields, "Refusal")
            ?? Field(fields, "Reason")
            ?? Field(fields, "Finding")
            ?? (string.IsNullOrWhiteSpace(error) ? stderr.Trim() : error);
        if (string.IsNullOrWhiteSpace(message))
            return [];
        var nextText = Field(fields, "Next");
        var next = ParseArgv(nextText);
        var hint = Field(fields, "Hint") ?? (next.Count == 0 ? nextText : null);
        return [new DaemonCommandDiagnostic(code, "error", message, hint, next)];
    }

    private static DaemonCommandDiagnostic? StructuredError(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("error", out var error)
            || error.ValueKind != JsonValueKind.Object)
            return null;

        var code = StringProperty(error, "code");
        var message = StringProperty(error, "message");
        if (code.Length == 0 && message.Length == 0)
            return null;
        var nextText = StringProperty(error, "next");
        var next = ParseArgv(nextText);
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (error.TryGetProperty("details", out var detailsValue)
            && detailsValue.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in detailsValue.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                    details[property.Name] = property.Value.GetString() ?? string.Empty;
                else if (property.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                    details[property.Name] = property.Value.GetRawText();
            }
        }

        return new DaemonCommandDiagnostic(
            code.Length == 0 ? "CORE_REFUSED" : code,
            "error",
            message,
            next.Count == 0 && nextText.Length > 0 ? nextText : null,
            next)
        {
            Details = details.Count == 0 ? null : details,
        };
    }

    private static IReadOnlyList<DaemonCommandDiagnostic> ReadDiagnosticArray(JsonElement diagnostics)
    {
        var result = new List<DaemonCommandDiagnostic>();
        foreach (var item in diagnostics.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            var code = item.TryGetProperty("code", out var codeValue)
                && codeValue.ValueKind == JsonValueKind.String
                    ? codeValue.GetString() ?? string.Empty
                    : string.Empty;
            var message = item.TryGetProperty("message", out var messageValue)
                && messageValue.ValueKind == JsonValueKind.String
                    ? messageValue.GetString() ?? string.Empty
                    : string.Empty;
            if (code.Length == 0 && message.Length == 0)
                continue;
            var severity = item.TryGetProperty("severity", out var severityValue)
                && severityValue.ValueKind == JsonValueKind.String
                    ? severityValue.GetString() ?? "error"
                    : "error";
            var hint = item.TryGetProperty("hint", out var hintValue)
                && hintValue.ValueKind == JsonValueKind.String
                    ? hintValue.GetString()
                    : null;
            var next = new List<string>();
            if (item.TryGetProperty("next", out var nextValue)
                && nextValue.ValueKind == JsonValueKind.Array)
            {
                foreach (var token in nextValue.EnumerateArray())
                    if (token.ValueKind == JsonValueKind.String)
                        next.Add(token.GetString() ?? string.Empty);
            }
            result.Add(new DaemonCommandDiagnostic(
                code.Length == 0 ? "CORE_REFUSED" : code,
                string.IsNullOrWhiteSpace(severity) ? "error" : severity,
                message,
                hint,
                next));
        }
        return result;
    }

    /// <summary>Splits the core's human-readable Next field into an argv a surface can run. A
    /// leading <c>rl</c> names the executable and is dropped; quoted segments stay one token. A
    /// placeholder or a sentence yields no tokens, so the hint keeps the original text instead.</summary>
    private static IReadOnlyList<string> ParseArgv(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        var tokens = new List<string>();
        var current = new StringBuilder();
        var quote = '\0';
        var started = false;
        foreach (var character in text.Trim())
        {
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }
                else
                {
                    current.Append(character);
                }
                started = true;
                continue;
            }
            if (character is '"' or '\'')
            {
                quote = character;
                started = true;
                continue;
            }
            if (char.IsWhiteSpace(character))
            {
                if (started)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    started = false;
                }
                continue;
            }
            current.Append(character);
            started = true;
        }
        if (started)
            tokens.Add(current.ToString());
        if (tokens.Count > 0 && tokens[0] == "rl")
            tokens.RemoveAt(0);
        // A token with a placeholder is documentation, not an invocation.
        if (tokens.Any(token => token.Contains('<') || token.Contains('>')))
            return [];
        return tokens;
    }

    private static string? Field(IReadOnlyList<DaemonCommandField> fields, string label)
    {
        foreach (var field in fields)
        {
            if (!string.Equals(field.Label, label, StringComparison.Ordinal))
                continue;
            var text = field.Value.Trim();
            if (text.Length > 0)
                return text;
        }
        return null;
    }

    private static IReadOnlyList<DaemonCommandField> ReadFields(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("fields", out var fields)
            || fields.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<DaemonCommandField>();
        foreach (var field in fields.EnumerateArray())
        {
            if (field.ValueKind != JsonValueKind.Object
                || !field.TryGetProperty("label", out var label)
                || label.ValueKind != JsonValueKind.String)
                continue;
            var value = field.TryGetProperty("value", out var text)
                && text.ValueKind == JsonValueKind.String
                ? text.GetString() ?? string.Empty
                : string.Empty;
            result.Add(new DaemonCommandField(label.GetString() ?? string.Empty, value));
        }
        return result;
    }

    private static string? CommandError(JsonElement data, string stderr)
    {
        if (data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("fields", out var fields)
            && fields.ValueKind == JsonValueKind.Array)
        {
            var error = Field(fields, "Error")
                ?? Field(fields, "Error code")
                ?? Field(fields, "Refusal")
                ?? Field(fields, "Launch");
            if (error is not null)
                return Field(fields, "Next") is { } next ? $"{error} Next: {next}" : error;
        }
        return string.IsNullOrWhiteSpace(stderr) ? null : stderr;
    }

    private static string? Field(JsonElement fields, string label)
    {
        foreach (var field in fields.EnumerateArray())
        {
            if (field.ValueKind != JsonValueKind.Object
                || !field.TryGetProperty("label", out var name)
                || name.ValueKind != JsonValueKind.String
                || !string.Equals(name.GetString(), label, StringComparison.Ordinal))
                continue;
            if (field.TryGetProperty("value", out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString()?.Trim();
                if (!string.IsNullOrEmpty(text))
                    return text;
            }
        }
        return null;
    }

    /// <summary>Serializes a JSON element compactly, preserving the core's own value exactly.</summary>
    private static string Serialize(JsonElement element) => Compact(element.GetRawText());

    private static readonly JsonSerializerOptions NameEncoder = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // JsonElement.GetRawText keeps the child's whitespace; the envelope consumers compare compact
    // JSON, so re-emit the same value without insignificant whitespace. Scalar tokens are copied
    // verbatim, so a string's escaping never changes.
    private static string Compact(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            var builder = new StringBuilder(raw.Length);
            Write(document.RootElement, builder);
            return builder.ToString();
        }
        catch (JsonException)
        {
            return raw;
        }
    }

    private static void Write(JsonElement element, StringBuilder builder)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                builder.Append('{');
                var first = true;
                foreach (var property in element.EnumerateObject())
                {
                    if (!first)
                        builder.Append(',');
                    first = false;
                    builder.Append(JsonSerializer.Serialize(property.Name, NameEncoder)).Append(':');
                    Write(property.Value, builder);
                }
                builder.Append('}');
                break;
            case JsonValueKind.Array:
                builder.Append('[');
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (index++ > 0)
                        builder.Append(',');
                    Write(item, builder);
                }
                builder.Append(']');
                break;
            default:
                builder.Append(element.GetRawText());
                break;
        }
    }

    /// <summary>Keeps at most <paramref name="max"/> characters and marks a cut with an ellipsis, so a
    /// pathological output never expands an error message.</summary>
    private static string Truncate(string value, int max)
    {
        var builder = new StringBuilder(value.Length);
        var runes = value.EnumerateRunes();
        var count = 0;
        foreach (var rune in runes)
        {
            if (count++ == max)
                return builder.Append('…').ToString();
            builder.Append(rune.ToString());
        }
        return builder.ToString();
    }
}
