namespace Rook.Desktop.Core.Preferences;

/// <summary>Locally stored shell layout customization: contribution visibility overrides,
/// preferred placement order and folded module groups. Independent of Library view preferences.</summary>
public sealed record LayoutPreferences
{
    /// <summary>Stable placement keys whose visibility differs from the module default.</summary>
    public string[] VisibilityOverrides { get; set; } = [];

    /// <summary>Preferred order of shell contributions, independent of module availability.</summary>
    public string[] PlacementOrder { get; set; } = [];

    /// <summary>Module groups folded in the expanded rail.</summary>
    public string[] FoldedGroups { get; set; } = [];

    internal LayoutPreferences Sanitize()
    {
        var overrides = PreferenceSanitization.SanitizeKeys(VisibilityOverrides);
        var order = PreferenceSanitization.SanitizeKeys(PlacementOrder);
        var groups = PreferenceSanitization.SanitizeKeys(FoldedGroups);
        if (ReferenceEquals(overrides, VisibilityOverrides)
            && ReferenceEquals(order, PlacementOrder)
            && ReferenceEquals(groups, FoldedGroups))
        {
            return this;
        }

        return this with
        {
            VisibilityOverrides = overrides,
            PlacementOrder = order,
            FoldedGroups = groups,
        };
    }

    internal LayoutPreferences MergeLegacy(string[]? visibility, string[]? order, string[]? groups)
    {
        var overrides = PreferenceSanitization.MergeKeys(VisibilityOverrides, visibility);
        var placement = PreferenceSanitization.MergeKeys(PlacementOrder, order);
        var folded = PreferenceSanitization.MergeKeys(FoldedGroups, groups);
        if (ReferenceEquals(overrides, VisibilityOverrides)
            && ReferenceEquals(placement, PlacementOrder)
            && ReferenceEquals(folded, FoldedGroups))
        {
            return this;
        }

        return this with
        {
            VisibilityOverrides = overrides,
            PlacementOrder = placement,
            FoldedGroups = folded,
        };
    }

    /// <inheritdoc />
    public bool Equals(LayoutPreferences? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null)
            return false;
        return PreferenceSanitization.KeysEqual(VisibilityOverrides, other.VisibilityOverrides)
            && PreferenceSanitization.KeysEqual(PlacementOrder, other.PlacementOrder)
            && PreferenceSanitization.KeysEqual(FoldedGroups, other.FoldedGroups);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        PreferenceSanitization.AddKeysHash(ref hash, VisibilityOverrides);
        PreferenceSanitization.AddKeysHash(ref hash, PlacementOrder);
        PreferenceSanitization.AddKeysHash(ref hash, FoldedGroups);
        return hash.ToHashCode();
    }
}

internal static class PreferenceSanitization
{
    public static string[] SanitizeKeys(string[]? keys)
    {
        if (keys is null || keys.Length == 0)
            return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        List<string>? output = null;
        for (var index = 0; index < keys.Length; index++)
        {
            var key = keys[index];
            if (string.IsNullOrWhiteSpace(key) || !seen.Add(key))
            {
                if (output is null)
                {
                    output = new List<string>(keys.Length);
                    output.AddRange(keys.AsSpan(0, index));
                }
                continue;
            }

            output?.Add(key);
        }

        return output?.ToArray() ?? keys;
    }

    public static string[]? SanitizeLegacyKeys(string[]? keys)
    {
        if (keys is null || keys.Length == 0)
            return null;
        var sanitized = SanitizeKeys(keys);
        return sanitized.Length == 0 ? null : sanitized;
    }

    public static string[] MergeKeys(string[] primary, string[]? legacy)
    {
        var secondary = SanitizeKeys(legacy);
        if (secondary.Length == 0)
            return primary;
        var seen = new HashSet<string>(primary, StringComparer.Ordinal);
        var additions = new List<string>();
        foreach (var key in secondary)
        {
            if (!seen.Add(key))
                continue;
            additions.Add(key);
        }

        if (additions.Count == 0)
            return primary;
        var result = new string[primary.Length + additions.Count];
        primary.CopyTo(result, 0);
        additions.CopyTo(result, primary.Length);
        return result;
    }

    public static bool KeysEqual(string[]? left, string[]? right) => left.AsSpan().SequenceEqual(right);

    public static void AddKeysHash(ref HashCode hash, string[]? keys)
    {
        if (keys is null || keys.Length == 0)
            return;
        hash.Add(keys.Length);
        foreach (var key in keys)
            hash.Add(key, StringComparer.Ordinal);
    }
}
