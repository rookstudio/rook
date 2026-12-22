using System.Text.Json.Serialization;

namespace Rook.Desktop.Core.Preferences;

/// <summary>Locally stored library view preferences. Row keys and collection names are validated
/// and deduplicated during sanitization.</summary>
public sealed record LibraryPreferences
{
    /// <summary>View layout token: <c>grid</c>, <c>portrait</c>, <c>list</c> or <c>table</c>.</summary>
    public string Layout { get; init; } = "grid";

    /// <summary>Sort token: <c>name</c>, <c>recent</c> or <c>time</c>.</summary>
    public string Sort { get; init; } = "recent";

    /// <summary>Whether sorting is descending.</summary>
    public bool Descending { get; init; } = true;

    /// <summary>Whether rows are displayed compactly.</summary>
    public bool Dense { get; init; }

    /// <summary>Show captions outside the cover image.</summary>
    public bool CaptionsBelow { get; init; }

    /// <summary>Keep recent games in the main grid instead of a separate shelf.</summary>
    public bool FlatGrid { get; init; }

    /// <summary>Fold the pinned section in the expanded sidebar.</summary>
    public bool PinsCollapsed { get; init; }

    /// <summary>Fold the collection section in the expanded sidebar.</summary>
    public bool CollectionsCollapsed { get; init; }

    /// <summary>Fold module shortcuts in the expanded sidebar.</summary>
    public bool ModulesCollapsed { get; init; }

    /// <summary>Module ids whose sidebar visibility differs from the default.</summary>
    public string[] ModuleVisibilityOverrides { get; init; } = [];

    /// <summary>Favorite library row keys, in display order.</summary>
    public string[] Favorites { get; init; } = [];

    /// <summary>Pinned library row keys, in display order.</summary>
    public string[] Pins { get; init; } = [];

    /// <summary>Named collections mapping collection name to ordered row keys.</summary>
    public Dictionary<string, string[]> Collections { get; init; } = [];

    internal LibraryPreferences Sanitize()
    {
        var layout = Layout is "grid" or "portrait" or "list" or "table" ? Layout : "grid";
        var sort = Sort is "name" or "recent" or "time" ? Sort : "name";
        var favorites = SanitizeKeys(Favorites);
        var pins = SanitizeKeys(Pins);
        var overrides = SanitizeKeys(ModuleVisibilityOverrides);
        var collections = SanitizeCollections(Collections);
        if (ReferenceEquals(layout, Layout)
            && ReferenceEquals(sort, Sort)
            && ReferenceEquals(favorites, Favorites)
            && ReferenceEquals(pins, Pins)
            && ReferenceEquals(overrides, ModuleVisibilityOverrides)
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
            ModuleVisibilityOverrides = overrides,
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
            && ModulesCollapsed == other.ModulesCollapsed
            && KeysEqual(ModuleVisibilityOverrides, other.ModuleVisibilityOverrides)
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
        hash.Add(ModulesCollapsed);
        AddKeysHash(ref hash, ModuleVisibilityOverrides);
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

    private static Dictionary<string, string[]> SanitizeCollections(
        Dictionary<string, string[]>? collections)
    {
        if (collections is null || collections.Count == 0)
            return collections ?? [];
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
