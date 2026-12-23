using System.Text.Json.Serialization;

namespace Rook.Desktop.Core.Preferences;

/// <summary>Locally stored library view preferences (layout, ordering and pinned row keys).
/// Favorites and named collections are owned by the module surface catalog; the legacy fields are
/// only read for one-time, repeat-safe migration and are cleared on success.</summary>
public sealed record LibraryPreferences
{
    /// <summary>View layout token: <c>grid</c>, <c>portrait</c>, <c>list</c> or <c>table</c>.</summary>
    public string Layout { get; set; } = "grid";

    /// <summary>Sort token: <c>name</c>, <c>recent</c> or <c>time</c>.</summary>
    public string Sort { get; set; } = "recent";

    /// <summary>Whether sorting is descending.</summary>
    public bool Descending { get; set; } = true;

    /// <summary>Whether rows are displayed compactly.</summary>
    public bool Dense { get; set; }

    /// <summary>Show captions outside the cover image.</summary>
    public bool CaptionsBelow { get; set; }

    /// <summary>Keep recent games in the main grid instead of a separate shelf.</summary>
    public bool FlatGrid { get; set; }

    /// <summary>Fold the pinned section in the expanded sidebar.</summary>
    public bool PinsCollapsed { get; set; }

    /// <summary>Fold the collection section in the expanded sidebar.</summary>
    public bool CollectionsCollapsed { get; set; }

    /// <summary>Stable placement keys whose visibility differs from the module default.</summary>
    public string[] VisibilityOverrides { get; set; } = [];

    /// <summary>Preferred order of shell contributions, independent of module availability.</summary>
    public string[] PlacementOrder { get; set; } = [];

    /// <summary>Module groups folded in the expanded rail.</summary>
    public string[] FoldedGroups { get; set; } = [];

    /// <summary>Legacy favorite library row keys in display order, read only to migrate into a
    /// module catalog surface. Cleared after a successful import and never written by the UI.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Favorites { get; set; }

    /// <summary>Pinned library row keys, in display order. Pins remain local shell layout state.</summary>
    public string[] Pins { get; set; } = [];

    /// <summary>Legacy named collections mapping collection name to ordered row keys, read only to
    /// migrate into a module catalog surface. Cleared after a successful import and never written
    /// by the UI.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string[]>? Collections { get; set; }

    internal LibraryPreferences Sanitize()
    {
        var layout = Layout is "grid" or "portrait" or "list" or "table" ? Layout : "grid";
        var sort = Sort is "name" or "recent" or "time" ? Sort : "name";
        var favorites = SanitizeLegacyKeys(Favorites);
        var pins = SanitizeKeys(Pins);
        var overrides = SanitizeKeys(VisibilityOverrides);
        var order = SanitizeKeys(PlacementOrder);
        var groups = SanitizeKeys(FoldedGroups);
        var collections = SanitizeLegacyCollections(Collections);
        if (ReferenceEquals(layout, Layout)
            && ReferenceEquals(sort, Sort)
            && ReferenceEquals(favorites, Favorites)
            && ReferenceEquals(pins, Pins)
            && ReferenceEquals(overrides, VisibilityOverrides)
            && ReferenceEquals(order, PlacementOrder)
            && ReferenceEquals(groups, FoldedGroups)
            && ReferenceEquals(collections, Collections))
        {
            return this;
        }

        return this with
        {
            Layout = layout,
            Sort = sort,
            Favorites = favorites,
            Pins = pins,
            VisibilityOverrides = overrides,
            PlacementOrder = order,
            FoldedGroups = groups,
            Collections = collections,
        };
    }

    /// <inheritdoc />
    public bool Equals(LibraryPreferences? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null)
            return false;
        return string.Equals(Layout, other.Layout, StringComparison.Ordinal)
            && string.Equals(Sort, other.Sort, StringComparison.Ordinal)
            && Descending == other.Descending
            && Dense == other.Dense
            && CaptionsBelow == other.CaptionsBelow
            && FlatGrid == other.FlatGrid
            && PinsCollapsed == other.PinsCollapsed
            && CollectionsCollapsed == other.CollectionsCollapsed
            && KeysEqual(VisibilityOverrides, other.VisibilityOverrides)
            && KeysEqual(PlacementOrder, other.PlacementOrder)
            && KeysEqual(FoldedGroups, other.FoldedGroups)
            && KeysEqual(Favorites, other.Favorites)
            && KeysEqual(Pins, other.Pins)
            && CollectionsEqual(Collections, other.Collections);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Layout, StringComparer.Ordinal);
        hash.Add(Sort, StringComparer.Ordinal);
        hash.Add(Descending);
        hash.Add(Dense);
        hash.Add(CaptionsBelow);
        hash.Add(FlatGrid);
        hash.Add(PinsCollapsed);
        hash.Add(CollectionsCollapsed);
        AddKeysHash(ref hash, VisibilityOverrides);
        AddKeysHash(ref hash, PlacementOrder);
        AddKeysHash(ref hash, FoldedGroups);
        AddKeysHash(ref hash, Favorites);
        AddKeysHash(ref hash, Pins);
        if (Collections is not null)
            foreach (var pair in Collections)
            {
                hash.Add(pair.Key, StringComparer.Ordinal);
                AddKeysHash(ref hash, pair.Value);
            }

        return hash.ToHashCode();
    }

    private static string[] SanitizeKeys(string[]? keys)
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

    private static string[]? SanitizeLegacyKeys(string[]? keys)
    {
        if (keys is null || keys.Length == 0)
            return null;
        var sanitized = SanitizeKeys(keys);
        return sanitized.Length == 0 ? null : sanitized;
    }

    private static Dictionary<string, string[]>? SanitizeLegacyCollections(
        Dictionary<string, string[]>? collections)
    {
        if (collections is null || collections.Count == 0)
            return null;
        var result = new Dictionary<string, string[]>(collections.Count, StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var (raw, values) in collections)
        {
            var name = raw.Trim();
            if (name.Length is < 1 or > 48 || result.ContainsKey(name))
            {
                changed = true;
                continue;
            }
            var keys = SanitizeKeys(values);
            result.Add(name, keys);
            changed |= raw != name || values != keys;
        }
        if (result.Count == 0)
            return null;
        return changed ? result : collections;
    }

    private static bool KeysEqual(string[]? left, string[]? right) => left.AsSpan().SequenceEqual(right);

    private static bool CollectionsEqual(
        Dictionary<string, string[]>? left,
        Dictionary<string, string[]>? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return (left?.Count ?? 0) == (right?.Count ?? 0);
        if (left.Count != right.Count)
            return false;
        // Order and casing are visible in the sidebar, regardless of the dictionary comparer.
        using var entries = right.GetEnumerator();
        foreach (var pair in left)
        {
            if (!entries.MoveNext() || entries.Current.Key != pair.Key || !KeysEqual(pair.Value, entries.Current.Value))
                return false;
        }

        return true;
    }

    private static void AddKeysHash(ref HashCode hash, string[]? keys)
    {
        if (keys is null || keys.Length == 0)
            return;
        hash.Add(keys.Length);
        foreach (var key in keys)
            hash.Add(key, StringComparer.Ordinal);
    }
}

/// <summary>Tokens for the independent shell presentation state. <see cref="Desktop"/> is the
/// normal shell; <see cref="Play"/> presents the Library route as the Play shelf while other
/// routes remain accessible without changing the mode.</summary>
public static class ShellPresentationModes
{
    /// <summary>Normal desktop shell presentation.</summary>
    public const string Desktop = "desktop";

    /// <summary>Play shelf presentation for the Library route.</summary>
    public const string Play = "play";

    /// <summary>Normalizes persisted tokens, falling back to <see cref="Desktop"/>.</summary>
    public static string Normalize(string? mode) =>
        string.Equals(mode?.Trim(), Play, StringComparison.OrdinalIgnoreCase)
            ? Play
            : Desktop;
}

/// <summary>Locally stored desktop UI preferences. These never contain credentials and are kept
/// separate from daemon product settings.</summary>
public sealed record DesktopPreferences
{
    /// <summary>Window width in device-independent pixels.</summary>
    public int WindowWidth { get; init; } = 1280;

    /// <summary>Window height in device-independent pixels.</summary>
    public int WindowHeight { get; init; } = 800;

    /// <summary>Closed window state token: <c>normal</c>, <c>maximized</c> or <c>minimized</c>.</summary>
    public string WindowState { get; init; } = "normal";

    /// <summary>Serialized last valid shell route token, or null before first navigation.</summary>
    public string? LastRoute { get; init; }

    /// <summary>Independent shell presentation token: <c>desktop</c> or <c>play</c>. Persisted
    /// separately from the route so switching presentation never creates a history entry.</summary>
    public string PresentationMode { get; init; } = ShellPresentationModes.Desktop;

    /// <summary>Sidebar width in device-independent pixels.</summary>
    public double SidebarWidth { get; init; } = 240;

    /// <summary>Whether the sidebar is collapsed.</summary>
    public bool SidebarCollapsed { get; init; }

    /// <summary>Whether the operation dock is open.</summary>
    public bool OperationDockOpen { get; init; } = true;

    /// <summary>Theme identifier token (for example <c>system</c>, <c>dark</c>, <c>light</c>).</summary>
    public string ThemeId { get; init; } = "system";

    /// <summary>Locale identifier token (for example <c>system</c> or <c>en</c>).</summary>
    public string Locale { get; init; } = "system";

    /// <summary>Library view preferences.</summary>
    public LibraryPreferences Library { get; init; } = new();

    internal DesktopPreferences Sanitize()
    {
        var width = WindowWidth is >= 320 and <= 10000 ? WindowWidth : 1280;
        var height = WindowHeight is >= 240 and <= 10000 ? WindowHeight : 800;
        var sidebar = double.IsFinite(SidebarWidth) && SidebarWidth is >= 100 and <= 2000
            ? SidebarWidth
            : 240;
        var windowState = WindowState is "normal" or "maximized" or "minimized"
            ? WindowState
            : "normal";
        return this with
        {
            WindowWidth = width,
            WindowHeight = height,
            WindowState = windowState,
            SidebarWidth = sidebar,
            LastRoute = string.IsNullOrWhiteSpace(LastRoute) ? null : LastRoute,
            PresentationMode = ShellPresentationModes.Normalize(PresentationMode),
            ThemeId = string.IsNullOrWhiteSpace(ThemeId) ? "system" : ThemeId,
            Locale = string.IsNullOrWhiteSpace(Locale) ? "system" : Locale,
            Library = (Library ?? new LibraryPreferences()).Sanitize(),
        };
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(typeof(DesktopPreferences))]
[JsonSerializable(typeof(LibraryPreferences))]
internal sealed partial class DesktopPreferencesJsonContext : JsonSerializerContext;
