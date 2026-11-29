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
            return new DaemonCommandResult(
                false,
                [],
                string.Empty,
                string.Empty,
                $"The launcher core did not return JSON: {Truncate($"{stdout} {stderr}".Trim(), 400)}",
                processExitCode);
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
                exitCode);
        }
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
