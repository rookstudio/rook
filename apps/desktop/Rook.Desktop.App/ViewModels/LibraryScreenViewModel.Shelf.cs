using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.Preferences;

namespace Rook.Desktop.App.ViewModels;

/// <summary>Sidebar collection; membership is stored by stable row key, never by title.</summary>
public sealed record LibraryCollection(string Name, int Count, bool Selected)
{
    /// <summary>Separate user names from built-in views.</summary>
    public string Scope => "collection:" + Name;
}

public sealed partial class LibraryScreenViewModel
{
    private readonly Action _showLibrary;
    private readonly Action<LibraryPreferences> _save;
    private readonly Action<string> _install;
    private LibraryPreferences _preferences;
    private IReadOnlyList<LibraryGameRow> _all = [], _matches = [], _offers = [];
    private readonly Dictionary<string, LibraryRowViewModel> _catalog = new(StringComparer.Ordinal);
    private string _scope = "all";
    private string _filter = "all";
    private string _availability = "all";
    private string _collectionName = string.Empty;

    /// <summary>Switch the active library section.</summary>
    public RelayCommand SelectScopeCommand { get; }
    /// <summary>Choose a visual presentation.</summary>
    public RelayCommand LayoutCommand { get; }
    /// <summary>Clear narrowing filters, or leave a genuinely empty section.</summary>
    public RelayCommand ResetCommand { get; }
    /// <summary>Create a named collection.</summary>
    public RelayCommand CreateCollectionCommand { get; }
    /// <summary>Current shortcuts, independent of the active search.</summary>
    public IReadOnlyList<LibraryRowViewModel> Pins { get; private set; } = [];
    /// <summary>Whether to show the shortcuts heading.</summary>
    public bool HasPins => Pins.Count != 0;
    /// <summary>Whether the expanded sidebar shows its pinned shortcuts.</summary>
    public bool PinsExpanded => !_preferences.PinsCollapsed;
    /// <summary>Whether the expanded sidebar shows its collection list.</summary>
    public bool CollectionsExpanded => !_preferences.CollectionsCollapsed;
    /// <summary>Whether the expanded sidebar shows module shortcuts.</summary>
    public bool ModulesExpanded => !_preferences.ModulesCollapsed;

    internal void ToggleModules()
    {
        Save(_preferences with { ModulesCollapsed = ModulesExpanded }, project: false);
        OnPropertyChanged(nameof(ModulesExpanded));
    }

    internal bool ShowsModule(string id) =>
        (id is "sharing" or "netplay" or "notes") != _preferences.ModuleVisibilityOverrides.Contains(id);

    internal void ToggleModule(string id) =>
        Save(_preferences with { ModuleVisibilityOverrides = Toggle(_preferences.ModuleVisibilityOverrides, id) }, project: false);

    /// <summary>Collections including empty ones.</summary>
    public IReadOnlyList<LibraryCollection> Collections { get; private set; } = [];
    /// <summary>Number of entries before filtering.</summary>
    public int Total => _catalog.Count;
    /// <summary>Unfiltered favorites count.</summary>
    public int FavoriteCount { get; private set; }
    /// <summary>All games section.</summary>
    public bool AllSelected => _scope == "all";
    /// <summary>Favorites section.</summary>
    public bool FavoritesSelected => _scope == "favorites";
    /// <summary>Recently played section.</summary>
    public bool RecentSelected => _scope == "recent";
    /// <summary>Active section title.</summary>
    public string Title => _scope switch
    {
        "all" => "Library",
        "recent" => "Recently played",
        "favorites" => "Favorites",
        _ => _scope["collection:".Length..],
    };
    /// <summary>Whether the collection management menu is available.</summary>
    public bool InCollection => _scope.StartsWith("collection:", StringComparison.Ordinal);
    /// <summary>Poster grid mode.</summary>
    public bool IsGrid => _preferences.Layout == "grid";
    /// <summary>Vertical cover mode.</summary>
    public bool IsPortrait => _preferences.Layout == "portrait";
    /// <summary>Detailed list mode.</summary>
    public bool IsList => _preferences.Layout == "list";
    /// <summary>Compact table mode.</summary>
    public bool IsTable => _preferences.Layout == "table";
    /// <summary>Use smaller posters and row padding.</summary>
    public bool Dense => _preferences.Dense;
    /// <summary>Place titles outside artwork in the main grid.</summary>
    public bool CaptionsBelow => _preferences.CaptionsBelow;
    /// <summary>Show a separate carousel when browsing by most recent.</summary>
    public bool HighlightRecent => !_preferences.FlatGrid;
    /// <summary>Number of leading games reserved for the recent shelf.</summary>
    public int HighlightCount { get; private set; }
    /// <summary>Number of library entries before narrowing by search or filters.</summary>
    public int ScopeCount { get; private set; }
    /// <summary>Games with local files, before applying the install tab.</summary>
    public int LocalCount { get; private set; }
    /// <summary>Games explicitly reported as not installed.</summary>
    public int MissingCount { get; private set; }
    /// <summary>All installation states, including unknown and module-only rows.</summary>
    public bool AllStates => _availability == "all";
    /// <summary>Installed tab selection.</summary>
    public bool LocalSelected => _availability == "local";
    /// <summary>Not installed tab selection.</summary>
    public bool MissingSelected => _availability == "missing";
    /// <summary>Location text in the title bar.</summary>
    public string Location => !AllSelected ? Title : LocalSelected ? "Installed" : MissingSelected ? "Not installed" : "All games";
    /// <summary>Applies independently of the installation tabs.</summary>
    public bool Filtered => _filter != "all" || SourceFilter is not null;
    /// <summary>Selected source, or null for all providers.</summary>
    public string? SourceFilter { get; private set; }
    /// <summary>Visible filter chip; includes all active refinements.</summary>
    public string FilterLabel
    {
        get
        {
            var status = _filter switch
            {
                "ready" => "Ready", "setup" => "Setup needed", "updates" => "Module updates",
                "modules" => "Module only", _ => null,
            };
            if (SourceFilter is null)
                return status ?? string.Empty;
            return status is null ? "Source: " + SourceFilter : $"{SourceFilter}  ·  {status}";
        }
    }
    /// <summary>Label for the sort control.</summary>
    public string SortLabel => Sort switch { "time" => "Play time", "recent" => "Recent", _ => "Name" };
    /// <summary>Active name sort.</summary>
    public bool SortedByName => Sort == "name";
    /// <summary>Active play-time sort.</summary>
    public bool SortedByTime => Sort == "time";
    /// <summary>Active last-played sort.</summary>
    public bool SortedByRecent => Sort == "recent";
    /// <summary>Whether to reverse the sort glyph.</summary>
    public bool Ascending => !Descending;
    /// <summary>Whether clearing the query or filters can restore this section.</summary>
    public bool Restricted => !AllStates || Filtered || !string.IsNullOrWhiteSpace(SearchText);
    /// <summary>Return to the current selection unless the section itself is empty.</summary>
    public string ResetLabel => Restricted ? "Clear search and filters" : "Show all games";
    /// <summary>Actionable empty result message.</summary>
    public string EmptyMessage => Restricted
        ? "No games match this search or filter."
        : FavoritesSelected ? "Select the star on a game to add it to Favorites."
        : RecentSelected ? "Games appear here after your first session."
        : "Drag games onto this collection in the sidebar, or use the game menu.";

    internal string Sort => RecentSelected ? "recent" : _preferences.Sort;
    internal bool CanHighlight => IsGrid && AllSelected && SortedByRecent && Descending && !Restricted;
    internal bool Descending => RecentSelected || _preferences.Descending;
    internal string Filter => _filter;
    internal IEnumerable<string> Sources => _catalog.Values.Select(row => row.Source).OfType<string>()
        .Where(source => !string.IsNullOrWhiteSpace(source)).Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.CurrentCultureIgnoreCase);
    internal IEnumerable<LibraryRowViewModel> GamesOnDisk => _catalog.Values.Where(row => row.HasFiles && row.CanOpen);
    internal IEnumerable<LibraryRowViewModel> Shortcuts => _catalog.Values.Where(row => row.CanOpen)
        .OrderBy(row => row.DisplayName, StringComparer.CurrentCultureIgnoreCase);
    internal bool Contains(string collection, string key) => _preferences.Collections[collection].Contains(key);

    /// <summary>Draft name; names must be distinct even if the case differs.</summary>
    public string CollectionName
    {
        get => _collectionName;
        set
        {
            if (SetProperty(ref _collectionName, value ?? string.Empty))
            {
                CreateCollectionCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(DuplicateName));
            }
        }
    }

    /// <summary>Indicates why the draft cannot be used.</summary>
    public bool DuplicateName => _preferences.Collections.Keys.Contains(CollectionName.Trim(), StringComparer.OrdinalIgnoreCase);
    private bool CanCreateCollection => CollectionName.Trim().Length is > 0 and <= 48 && !DuplicateName;

    private void CreateCollection()
    {
        var name = CollectionName.Trim();
        CollectionName = string.Empty;
        var collections = CopyCollections();
        collections.Add(name, []);
        Save(_preferences with { Collections = collections, CollectionsCollapsed = false });
        SelectScope("collection:" + name);
    }

    internal void DeleteCollection(string name)
    {
        var collections = CopyCollections();
        if (!collections.Remove(name))
            return;
        if (_scope == "collection:" + name)
            _scope = "all";
        Save(_preferences with { Collections = collections });
    }

    private Dictionary<string, string[]> CopyCollections() => new(_preferences.Collections, StringComparer.OrdinalIgnoreCase);

    internal void ToggleCollection(string name, string key)
    {
        var collections = CopyCollections();
        if (!collections.TryGetValue(name, out var keys))
            return;
        collections[name] = Toggle(keys, key);
        // Rebuilding the shelf here would send the carousel back to its first page.
        var affectsShelf = InCollection && string.Equals(Title, name, StringComparison.OrdinalIgnoreCase);
        Save(_preferences with { Collections = collections }, project: affectsShelf);
        if (!affectsShelf)
        {
            UpdateCollections();
            OnPropertyChanged(nameof(Collections));
        }
    }

    internal void ToggleFavorite(string key)
    {
        if (!_catalog.TryGetValue(key, out var game))
            return;
        game.IsFavorite = !game.IsFavorite;
        FavoriteCount += game.IsFavorite ? 1 : -1;
        Save(_preferences with { Favorites = Toggle(_preferences.Favorites, key) }, project: FavoritesSelected);
        OnPropertyChanged(nameof(FavoriteCount));
    }

    internal void TogglePin(string key)
    {
        if (!_catalog.TryGetValue(key, out var game) || !game.CanOpen)
            return;
        game.IsPinned = !game.IsPinned;
        Save(_preferences with { Pins = Toggle(_preferences.Pins, key), PinsCollapsed = false }, project: false);
        UpdatePins();
        OnPropertyChanged(nameof(Pins));
        OnPropertyChanged(nameof(HasPins));
        OnPropertyChanged(nameof(PinsExpanded));
    }

    internal void ToggleSection(bool pins)
    {
        Save(pins ? _preferences with { PinsCollapsed = PinsExpanded }
            : _preferences with { CollectionsCollapsed = CollectionsExpanded }, project: false);
        OnPropertyChanged(pins ? nameof(PinsExpanded) : nameof(CollectionsExpanded));
    }

    private static string[] Toggle(string[] keys, string key) => keys.Contains(key)
        ? keys.Where(item => item != key).ToArray() : [.. keys, key];

    internal void ToggleDensity() => Save(_preferences with { Dense = !Dense });
    internal void ToggleCaptions() => Save(_preferences with { CaptionsBelow = !CaptionsBelow });
    internal void ToggleHighlight() => Save(_preferences with { FlatGrid = HighlightRecent });
    internal void SetAvailability(string availability)
    {
        if (_availability == availability)
            return;
        _availability = availability;
        Project();
    }

    internal void SetSource(string? source)
    {
        SourceFilter = source;
        Project();
    }

    internal void ClearRefinements()
    {
        SourceFilter = null;
        SetFilter("all");
    }

    internal void SetSort(string sort, bool descending) => Save(_preferences with { Sort = sort, Descending = descending });
    internal void SetFilter(string filter)
    {
        _filter = filter;
        Project();
    }

    private void SetLayout(string? layout)
    {
        if (layout is "grid" or "portrait" or "list" or "table" && layout != _preferences.Layout)
            Save(_preferences with { Layout = layout });
    }

    private void Save(LibraryPreferences next, bool project = true)
    {
        _preferences = next;
        _save(next);
        if (project)
            Project();
    }

    private void ResetFilters() => SelectScope(Restricted ? _scope : "all");

    private void SelectScope(string scope)
    {
        _scope = scope;
        _filter = "all";
        _availability = "all";
        SourceFilter = null;
        if (SearchText.Length > 0)
            SearchText = string.Empty;
        else
            Project();
        _showLibrary();
    }

    private void RebuildCatalog()
    {
        _catalog.Clear();
        var favorites = _preferences.Favorites.ToHashSet(StringComparer.Ordinal);
        var pins = _preferences.Pins.ToHashSet(StringComparer.Ordinal);
        FavoriteCount = 0;
        foreach (var row in _all)
        {
            if (!row.IsInstalled)
                continue;
            var favorite = favorites.Contains(row.Key);
            if (favorite)
                FavoriteCount++;
            _catalog[row.Key] = new LibraryRowViewModel(row, _openRow, _install, favorite, pins.Contains(row.Key));
        }
        UpdatePins();
    }

    private void UpdatePins() => Pins = _preferences.Pins.Select(key => _catalog.GetValueOrDefault(key))
        .OfType<LibraryRowViewModel>().Where(item => item.CanOpen).ToArray();

    private bool InScope(LibraryRowViewModel row, HashSet<string>? members) =>
        (!FavoritesSelected || row.IsFavorite) && (!RecentSelected || row.LastPlayed.HasValue)
        && (members is null || members.Contains(row.Key));

    private bool MatchesFilter(LibraryRowViewModel row) =>
        (SourceFilter is null || string.Equals(row.Source, SourceFilter, StringComparison.OrdinalIgnoreCase))
        && _filter switch
        {
            "ready" => row.IsReady,
            "setup" => !row.IsReady && row.CanOpen,
            "updates" => row.HasUpdate,
            "modules" => !row.CanOpen,
            _ => true,
        };

    private IEnumerable<LibraryRowViewModel> VisibleRows(HashSet<string>? members)
    {
        LocalCount = MissingCount = 0;
        foreach (var match in _matches)
        {
            if (!_catalog.TryGetValue(match.Key, out var row) || !InScope(row, members) || !MatchesFilter(row))
                continue;
            if (row.HasFiles)
                LocalCount++;
            if (row.NeedsDownload)
                MissingCount++;
            if (AllStates || (LocalSelected && row.HasFiles) || (MissingSelected && row.NeedsDownload))
                yield return row;
        }
    }

    private void UpdateCollections() =>
        Collections = _preferences.Collections.Select(pair => new LibraryCollection(
            pair.Key, pair.Value.Count(_catalog.ContainsKey), _scope == "collection:" + pair.Key)).ToArray();

    private void Project()
    {
        UpdateCollections();
        var members = InCollection ? _preferences.Collections[Title].ToHashSet(StringComparer.Ordinal) : null;
        ScopeCount = AllSelected ? Total : FavoritesSelected ? FavoriteCount :
            RecentSelected ? _catalog.Values.Count(row => row.LastPlayed.HasValue) : members!.Count(_catalog.ContainsKey);
        var rows = VisibleRows(members);
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        _installed = Sort switch
        {
            "recent" => (Descending ? rows.OrderByDescending(row => row.LastPlayed) : rows.OrderBy(row => row.LastPlayed))
                .ThenBy(row => row.DisplayName, comparer).ToArray(),
            "time" => (Descending ? rows.OrderByDescending(row => row.Seconds) : rows.OrderBy(row => row.Seconds))
                .ThenBy(row => row.DisplayName, comparer).ToArray(),
            _ => (Descending ? rows.OrderByDescending(row => row.DisplayName, comparer) : rows.OrderBy(row => row.DisplayName, comparer)).ToArray(),
        };
        HighlightCount = 0;
        if (CanHighlight && HighlightRecent)
        {
            while (HighlightCount < Math.Min(8, _installed.Length) && _installed[HighlightCount].LastPlayed.HasValue)
                HighlightCount++;
        }
        HasInstalledGames = _installed.Length > 0;
        OnPropertyChanged(nameof(InstalledGames));
        HasNoMatches = HasLoaded && !IsEmpty && !HasInstalledGames;
        OnAllPropertiesChanged();
    }
}
