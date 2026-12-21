using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Sandbox.Guest;

/// <summary>Shared strict JSON settings for guest runtime messages and persisted state.</summary>
internal static class GuestJson
{
    internal static readonly JsonSerializerOptions Options = CreateOptions();

    /// <summary>Strict options for guest plugin export payloads: unknown members are refused so a
    /// worker cannot smuggle extra host or contract fields across the seam.</summary>
    internal static readonly JsonSerializerOptions StrictOptions = CreateStrictOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            MaxDepth = 64,
            WriteIndented = false,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static JsonSerializerOptions CreateStrictOptions()
    {
        var options = CreateOptions();
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        return options;
    }

    internal static bool HasControl(string value)
    {
        foreach (var character in value)
        {
            if (character == '\0' || char.IsControl(character))
                return true;
        }

        return false;
    }

    internal static bool TryGetUtf8ByteCount(string value, out int byteCount)
    {
        try
        {
            byteCount = Encoding.UTF8.GetByteCount(value);
            return true;
        }
        catch (EncoderFallbackException)
        {
            byteCount = 0;
            return false;
        }
    }

    internal static JsonDocument ParseStrict(string json, int maxBytes, int maxDepth = 32)
    {
        if (json is null)
            throw new JsonException("JSON text is null.");
        if (!TryGetUtf8ByteCount(json, out var bytes) || bytes > maxBytes)
            throw new JsonException($"JSON text exceeds {maxBytes} UTF-8 bytes.");
        return JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = maxDepth,
        });
    }

    internal static string? FindDuplicateProperty(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                    return property.Name;
                var nested = FindDuplicateProperty(property.Value);
                if (nested is not null)
                    return nested;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindDuplicateProperty(item);
                if (nested is not null)
                    return nested;
            }
        }

        return null;
    }
}
