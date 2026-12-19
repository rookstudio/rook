using System.Text.Json;

namespace Re.Modules;

/// <summary>Strict JSON object checks shared by the manifest, registry and registry-index readers.
/// Duplicate object properties are refused before the serializer can silently keep the last one;
/// presence-sensitive fields can require exactly one explicitly spelled property.</summary>
internal static class StrictJson
{
    internal static bool TryParseObject(
        string json,
        string label,
        out JsonDocument? document,
        out string? error)
    {
        document = null;
        error = null;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            error = $"{label} is not valid JSON: {exception.Message}";
            return false;
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            error = $"{label} root must be a JSON object.";
            document.Dispose();
            document = null;
            return false;
        }

        var duplicate = FindDuplicateProperty(document.RootElement, "$");
        if (duplicate is not null)
        {
            error = $"{label} contains duplicate JSON property '{duplicate}'.";
            document.Dispose();
            document = null;
            return false;
        }

        return true;
    }

    internal static int CountProperty(JsonElement root, string name)
    {
        var count = 0;
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                count++;
        }

        return count;
    }

    private static string? FindDuplicateProperty(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                    return property.Name;
                var nested = FindDuplicateProperty(property.Value, path + "." + property.Name);
                if (nested is not null)
                    return nested;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindDuplicateProperty(item, path + "[" + index + "]");
                if (nested is not null)
                    return nested;
                index++;
            }
        }

        return null;
    }
}
