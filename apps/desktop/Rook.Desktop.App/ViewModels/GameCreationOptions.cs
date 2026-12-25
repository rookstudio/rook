using Re.Product;

namespace Rook.Desktop.App.ViewModels;

/// <summary>Validates target creation options against the fields a game declares for its
/// workspace. The host owns the target name; the game still validates every option it receives.</summary>
internal static class GameCreationOptions
{
    /// <summary>Resolves submitted values into the exact option map sent to the game. Values are
    /// trimmed and blank optional values are omitted; malformed declarations, unexpected keys,
    /// missing required values, invalid choices and nonblank hidden values are refused.
    /// <paramref name="options"/> is null when no option was submitted.</summary>
    internal static bool TryResolve(
        IReadOnlyList<GameCreationField> fields,
        IReadOnlyDictionary<string, string>? values,
        out Dictionary<string, string>? options)
    {
        options = null;
        if (fields is null)
            return false;
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field is null || string.IsNullOrWhiteSpace(field.Key))
                return false;
            if (field.WhenSet is not null && !declared.Contains(field.WhenSet))
                return false;
            if (!declared.Add(field.Key))
                return false;
        }
        if (values is not null)
        {
            foreach (var key in values.Keys)
            {
                if (!declared.Contains(key))
                    return false;
            }
        }
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var visible = field.WhenSet is null || resolved.ContainsKey(field.WhenSet);
            string? value = null;
            if (values is not null && values.TryGetValue(field.Key, out var raw))
            {
                var trimmed = raw?.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                    value = trimmed;
            }
            if (!visible)
            {
                if (value is not null)
                    return false;
                continue;
            }
            if (value is null)
            {
                if (field.Required)
                    return false;
                continue;
            }
            if (field.Choices is not null && !field.Choices.ContainsKey(value))
                return false;
            resolved.Add(field.Key, value);
        }
        if (resolved.Count > 0)
            options = resolved;
        return true;
    }
}
