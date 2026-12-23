using System.Security.Cryptography;
using System.Text.Json;

namespace Re.Modules;

/// <summary>Shared validation helpers for module inventories, registries and release authority
/// documents. Identifiers, versions, dependency pins and registry display text use one canonical
/// grammar across all signed and local documents.</summary>
internal static class ModuleValidation
{
    internal static bool IsIdentifier(string? value, int maximum)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maximum || value[0] is < 'a' or > 'z')
            return false;
        var afterSeparator = false;
        for (var index = 1; index < value.Length; index++)
        {
            var character = value[index];
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                afterSeparator = false;
                continue;
            }
            if (character is '.' or '/' or '-')
            {
                if (afterSeparator)
                    return false;
                afterSeparator = true;
                continue;
            }
            return false;
        }
        return !afterSeparator;
    }

    internal static bool IsVersion(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64)
            return false;
        var dash = value.IndexOf('-');
        var core = dash >= 0 ? value[..dash] : value;
        if (dash >= 0)
        {
            var suffix = value[(dash + 1)..];
            if (suffix.Length == 0)
                return false;
            foreach (var character in suffix)
            {
                if (character is not ((>= '0' and <= '9')
                    or (>= 'a' and <= 'z')
                    or (>= 'A' and <= 'Z')
                    or '.'
                    or '-'))
                {
                    return false;
                }
            }
        }
        var parts = core.Split('.');
        if (parts.Length != 3)
            return false;
        foreach (var part in parts)
        {
            if (part.Length == 0)
                return false;
            foreach (var character in part)
            {
                if (character is not (>= '0' and <= '9'))
                    return false;
            }
        }
        return true;
    }

    internal static bool IsLowerHexDigest(string? value)
    {
        if (value is not { Length: 64 })
            return false;
        foreach (var character in value)
        {
            if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
                return false;
        }
        return true;
    }

    internal static bool TryParseDependency(
        string? value,
        out string id,
        out string version,
        out string digest)
    {
        id = string.Empty;
        version = string.Empty;
        digest = string.Empty;
        if (string.IsNullOrEmpty(value) || value.Length > 512)
            return false;
        var at = value.IndexOf('@');
        if (at <= 0)
            return false;
        var hash = value.IndexOf('#', at + 1);
        if (hash <= at + 1 || hash == value.Length - 1)
            return false;
        id = value[..at];
        version = value[(at + 1)..hash];
        digest = value[(hash + 1)..];
        return IsIdentifier(id, 128) && IsVersion(version) && IsLowerHexDigest(digest);
    }

    internal static Dictionary<string, JsonElement> ExactProperties(
        JsonElement element,
        IReadOnlyList<string> expected,
        string label)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{label} must be an object.");
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!values.TryAdd(property.Name, property.Value))
                throw new InvalidDataException($"{label} contains duplicate field '{property.Name}'.");
        }
        foreach (var name in expected)
        {
            if (!values.ContainsKey(name))
                throw new InvalidDataException($"{label} is missing required field '{name}'.");
        }
        foreach (var name in values.Keys)
        {
            if (!expected.Contains(name, StringComparer.Ordinal))
                throw new InvalidDataException($"{label} contains unknown field '{name}'.");
        }
        return values;
    }

    internal static IReadOnlyList<ModuleTrustKeyMaterial>? SingleKey(ECDsa? key)
    {
        if (key is null)
            return null;
        return
        [
            new ModuleTrustKeyMaterial(
                "default",
                key,
                ModuleTrustVerifier.ComputeSignerHash(key)),
        ];
    }

    /// <summary>Verifies a document signature against every key in order; the first match wins.</summary>
    internal static string? VerifySignature(
        IReadOnlyList<ModuleTrustKeyMaterial> keys,
        byte[] data,
        string? signature)
    {
        string? lastError = null;
        foreach (var key in keys)
        {
            lastError = ModuleTrustVerifier.VerifySignature(key.Key, data, signature);
            if (lastError is null)
                return null;
        }

        return keys.Count == 1
            ? lastError
            : $"does not match any of the {keys.Count} configured trust keys: {lastError}";
    }

    internal static bool SafeText(string? text, int maximumLength = int.MaxValue) =>
        text is null
        || (text.Length <= maximumLength
            && !text.Any(character => character is '\t' or '\r' or '\n' || char.IsControl(character)));

    internal static bool IsTag(string? tag) =>
        tag is { Length: > 0 and <= 32 }
        && char.IsAsciiLetterLower(tag[0])
        && tag.All(character => char.IsAsciiLetterLower(character)
            || char.IsAsciiDigit(character)
            || character is '-' or '.');
}
