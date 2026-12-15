using System.Text.Json;

namespace Re.GameKit;

/// <summary>The newline-delimited frame a follow session writes for one log line, and the parser a
/// host uses to turn that frame back into a level and message. Human-readable output is a separate
/// rendering, so a machine stream never has to guess from a prefix.</summary>
public static class LogStream
{
    /// <summary>The frame type discriminator.</summary>
    public const string FrameType = "log";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Formats one redacted record as a single JSON frame.</summary>
    public static string Format(LogRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return JsonSerializer.Serialize(new
        {
            type = FrameType,
            level = Name(record.Level),
            message = record.Text,
        }, Json);
    }

    /// <summary>Writes one record: a JSON frame on a machine surface, or a compact level-prefixed
    /// line on a human one. The caller owns redaction before calling either form.</summary>
    public static void Write(TextWriter writer, LogRecord record, bool machineReadable)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(record);
        if (machineReadable)
        {
            writer.Write(Format(record));
            writer.Write('\n');
            return;
        }

        writer.Write(record.Level == LogLevel.Unknown
            ? record.Text
            : $"[{Name(record.Level)}] {record.Text}");
        writer.Write('\n');
    }

    /// <summary>Reads one log frame. A plain line or another JSON frame returns false; an unknown
    /// level name is preserved as <see cref="LogLevel.Unknown"/> rather than rejecting the
    /// message.</summary>
    public static bool TryParse(
        string? line,
        out LogLevel level,
        out string message)
    {
        level = LogLevel.Unknown;
        message = string.Empty;
        if (string.IsNullOrWhiteSpace(line) || line.TrimStart()[0] != '{')
            return false;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String
                || !string.Equals(type.GetString(), FrameType, StringComparison.Ordinal)
                || !root.TryGetProperty("message", out var text)
                || text.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            message = text.GetString() ?? string.Empty;
            if (root.TryGetProperty("level", out var value)
                && value.ValueKind == JsonValueKind.String
                && LogLevelParser.TryParse(value.GetString(), out var parsed))
            {
                level = parsed;
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The lower-case token used on the wire and in human prefixes.</summary>
    public static string Name(LogLevel level) =>
        level == LogLevel.Unknown ? "unknown" : level.ToString().ToLowerInvariant();
}
