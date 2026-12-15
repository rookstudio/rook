namespace Re.Product;

/// <summary>The single game-id matching rule shared by platform services: exact case-insensitive
/// equality plus the documented <c>eco:</c> short/qualified alias. A game adapter may register a
/// short id while callers name its <c>eco:&lt;id&gt;</c> form, or the reverse.</summary>
public static class GameIdAliases
{
    /// <summary>The ecosystem qualification prefix paired with a short game id.</summary>
    public const string EcosystemPrefix = "eco:";

    /// <summary>Returns whether two non-empty game ids name the same game: exact
    /// case-insensitive equality, or one id is <c>eco:</c>-qualified and the other is its short
    /// form. Null, empty and whitespace ids never match.</summary>
    public static bool Matches(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;
        return string.Equals(Qualify(left), Qualify(right), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns the short form of <paramref name="id"/> by removing one leading
    /// <c>eco:</c> prefix. An unqualified id is returned trimmed, and null or whitespace yields
    /// null.</summary>
    public static string? Short(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var trimmed = id.Trim();
        if (!trimmed.StartsWith(EcosystemPrefix, StringComparison.OrdinalIgnoreCase))
            return trimmed;
        var shortId = trimmed[EcosystemPrefix.Length..];
        return shortId.Length == 0 ? null : shortId;
    }

    /// <summary>Returns <paramref name="id"/> with the <c>eco:</c> qualification when it does not
    /// already carry it.</summary>
    public static string Qualify(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var trimmed = id.Trim();
        return trimmed.StartsWith(EcosystemPrefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : EcosystemPrefix + trimmed;
    }
}
