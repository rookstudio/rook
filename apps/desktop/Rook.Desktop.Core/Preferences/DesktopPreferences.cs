using System.Text.Json.Serialization;

namespace Rook.Desktop.Core.Preferences;

/// <summary>Locally stored library view preferences (view layout, sorting, density and pinned row
/// keys). Favorites and named collections are owned by the module surface catalog; the legacy
/// fields are only read for one-time, repeat-safe migration and are cleared on success. Shell
/// customization (visibility, placement, folded groups) lives in <see cref="LayoutPreferences"/>.</summary>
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

    /// <summary>Legacy shell visibility overrides read from pre-split files and migrated into
    /// <see cref="DesktopPreferences.Layout"/> on load. Never written back.</summary>
    [JsonInclude]
    [JsonPropertyName("visibilityOverrides")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string[]? LegacyVisibilityOverrides { get; set; }

    /// <summary>Legacy shell placement order read from pre-split files and migrated into
    /// <see cref="DesktopPreferences.Layout"/> on load. Never written back.</summary>
    [JsonInclude]
    [JsonPropertyName("placementOrder")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string[]? LegacyPlacementOrder { get; set; }

    /// <summary>Legacy folded shell groups read from pre-split files and migrated into
    /// <see cref="DesktopPreferences.Layout"/> on load. Never written back.</summary>
    [JsonInclude]
    [JsonPropertyName("foldedGroups")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string[]? LegacyFoldedGroups { get; set; }

    /// <summary>Legacy favorite library row keys in display order, read only to migrate into a
    /// module catalog surface. Cleared after a successful import and never written by the UI.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Favorites { get; set; }

    /// <summary>Pinned library row keys, in display order. Pins remain local library preferences.</summary>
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
        var favorites = PreferenceSanitization.SanitizeLegacyKeys(Favorites);
        var pins = PreferenceSanitization.SanitizeKeys(Pins);
        var collections = SanitizeLegacyCollections(Collections);
        var hasLegacyLayout = LegacyVisibilityOverrides is not null
            || LegacyPlacementOrder is not null
            || LegacyFoldedGroups is not null;
        if (ReferenceEquals(layout, Layout)
            && ReferenceEquals(sort, Sort)
            && ReferenceEquals(favorites, Favorites)
            && ReferenceEquals(pins, Pins)
            && ReferenceEquals(collections, Collections)
            && !hasLegacyLayout)
        {
            return this;
        }

        return this with
        {
            Layout = layout,
            Sort = sort,
            Favorites = favorites,
            Pins = pins,
            Collections = collections,
            LegacyVisibilityOverrides = null,
            LegacyPlacementOrder = null,
            LegacyFoldedGroups = null,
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
            && PreferenceSanitization.KeysEqual(Favorites, other.Favorites)
            && PreferenceSanitization.KeysEqual(Pins, other.Pins)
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
        PreferenceSanitization.AddKeysHash(ref hash, Favorites);
        PreferenceSanitization.AddKeysHash(ref hash, Pins);
        if (Collections is not null)
            foreach (var pair in Collections)
            {
                hash.Add(pair.Key, StringComparer.Ordinal);
                PreferenceSanitization.AddKeysHash(ref hash, pair.Value);
            }

        return hash.ToHashCode();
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
            var keys = PreferenceSanitization.SanitizeKeys(values);
            result.Add(name, keys);
            changed |= raw != name || values != keys;
        }
        if (result.Count == 0)
            return null;
        return changed ? result : collections;
    }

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
            if (!entries.MoveNext() || entries.Current.Key != pair.Key
                || !PreferenceSanitization.KeysEqual(pair.Value, entries.Current.Value))
                return false;
        }

        return true;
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

/// <summary>Normalization for shell-owned appearance tokens independent of theme application.</summary>
public static class ShellAppearance
{
    /// <summary>Outline-only glyph style token.</summary>
    public const string LineGlyphStyle = "line";

    /// <summary>Regular glyph style token and default.</summary>
    public const string RegularGlyphStyle = "regular";

    /// <summary>Duotone glyph style token.</summary>
    public const string DuoGlyphStyle = "duo";

    /// <summary>Ember accent token and default.</summary>
    public const string EmberAccent = "ember";

    /// <summary>Lagoon accent token.</summary>
    public const string LagoonAccent = "lagoon";

    /// <summary>Iris accent token.</summary>
    public const string IrisAccent = "iris";

    /// <summary>Rose accent token.</summary>
    public const string RoseAccent = "rose";

    /// <summary>Moss accent token.</summary>
    public const string MossAccent = "moss";

    /// <summary>Sky accent token.</summary>
    public const string SkyAccent = "sky";

    /// <summary>Normalizes glyph style tokens: <c>line</c>, <c>regular</c> or <c>duo</c>,
    /// falling back to <see cref="RegularGlyphStyle"/> for invalid values.</summary>
    public static string NormalizeGlyphStyle(string? glyphStyle) =>
        glyphStyle?.Trim().ToLowerInvariant() switch
        {
            LineGlyphStyle => LineGlyphStyle,
            DuoGlyphStyle => DuoGlyphStyle,
            _ => RegularGlyphStyle,
        };

    /// <summary>Normalizes accent tokens: <c>ember</c>, <c>lagoon</c>, <c>iris</c>, <c>rose</c>,
    /// <c>moss</c> or <c>sky</c>, falling back to <see cref="EmberAccent"/> for invalid values.</summary>
    public static string NormalizeAccent(string? accent) =>
        accent?.Trim().ToLowerInvariant() switch
        {
            LagoonAccent => LagoonAccent,
            IrisAccent => IrisAccent,
            RoseAccent => RoseAccent,
            MossAccent => MossAccent,
            SkyAccent => SkyAccent,
            _ => EmberAccent,
        };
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

    /// <summary>Whether effectful actions show the technical detailed review instead of the
    /// default plain confirmation. Off by default.</summary>
    public bool DetailedReview { get; init; }

    /// <summary>Theme identifier token (for example <c>system</c>, <c>dark</c>, <c>light</c>).</summary>
    public string ThemeId { get; init; } = "system";

    /// <summary>Shell glyph style token: <c>line</c>, <c>regular</c> or <c>duo</c>.</summary>
    public string SelectedGlyphStyle { get; init; } = ShellAppearance.RegularGlyphStyle;

    /// <summary>Whether glyph transitions animate.</summary>
    // A missing init-only bool is passed as false by the generated JSON constructor.
    // Use a setter so pre-appearance profiles retain the enabled default.
    public bool AnimateGlyphs { get; set; } = true;

    /// <summary>Shell accent token: <c>ember</c>, <c>lagoon</c>, <c>iris</c>, <c>rose</c>,
    /// <c>moss</c> or <c>sky</c>.</summary>
    public string SelectedAccent { get; init; } = ShellAppearance.EmberAccent;

    /// <summary>Locale identifier token (for example <c>system</c> or <c>en</c>).</summary>
    public string Locale { get; init; } = "system";

    /// <summary>Shell layout customization: visibility overrides, placement order and folded groups.</summary>
    public LayoutPreferences Layout { get; init; } = new();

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
        var library = Library ?? new LibraryPreferences();
        var layout = (Layout ?? new LayoutPreferences()).Sanitize()
            .MergeLegacy(
                library.LegacyVisibilityOverrides,
                library.LegacyPlacementOrder,
                library.LegacyFoldedGroups);
        return this with
        {
            WindowWidth = width,
            WindowHeight = height,
            WindowState = windowState,
            SidebarWidth = sidebar,
            LastRoute = string.IsNullOrWhiteSpace(LastRoute) ? null : LastRoute,
            PresentationMode = ShellPresentationModes.Normalize(PresentationMode),
            ThemeId = string.IsNullOrWhiteSpace(ThemeId) ? "system" : ThemeId,
            SelectedGlyphStyle = ShellAppearance.NormalizeGlyphStyle(SelectedGlyphStyle),
            SelectedAccent = ShellAppearance.NormalizeAccent(SelectedAccent),
            Locale = string.IsNullOrWhiteSpace(Locale) ? "system" : Locale,
            Layout = layout,
            Library = library.Sanitize(),
        };
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(typeof(DesktopPreferences))]
[JsonSerializable(typeof(LayoutPreferences))]
[JsonSerializable(typeof(LibraryPreferences))]
internal sealed partial class DesktopPreferencesJsonContext : JsonSerializerContext;
