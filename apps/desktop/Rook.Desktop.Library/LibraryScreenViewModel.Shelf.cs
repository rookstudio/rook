using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.Preferences;

namespace Rook.Desktop.Library;

/// <summary>Sidebar collection; membership is stored by canonical catalog entry id, never by title.</summary>
public sealed record LibraryCollection(string Name, int Count, bool Selected) : ILibraryFolder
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
    private Dictionary<string, LibraryRowViewModel> _catalog = new(StringComparer.Ordinal);
    private Dictionary<string, int> _catalogOrder = new(StringComparer.Ordinal);
    private bool _favoritesDirty;
    private bool _pinsDirty;
    private bool _catalogDirty;
    private readonly Dictionary<string, SurfaceGame> _entriesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _canonicalIdByRowKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _canonicalByLookup = new(StringComparer.Ordinal);
    private ModuleSurface? _catalogSurface;
    private ModuleSurface? _coreCatalogSurface;
    private bool _rowsInitialized;
    private bool _surfaceInitialized;
    private PresentedError? _editError;
    private Task _editTail = Task.CompletedTask;
    private int _pendingEdits;
    private bool _migrationQueued;
    private string? _migrationAttemptedSignature;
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
    /// <summary>Whether a surface catalog edit or migration is in flight.</summary>
    public bool IsEditPending => _pendingEdits > 0;

    public LibraryPreferences LayoutPreferences => _preferences;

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
            var source = Presentation.SourceLabel(SourceFilter) ?? SourceFilter;
            return status is null ? "Source: " + source : $"{source}  ·  {status}";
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

    public string Sort => RecentSelected ? "recent" : _preferences.Sort;
    public bool CanHighlight => IsGrid && AllSelected && SortedByRecent && Descending && !Restricted;
    public bool Descending => RecentSelected || _preferences.Descending;
    public string Filter => _filter;
    public IEnumerable<string> Sources => _catalog.Values.Select(row => row.Source).OfType<string>()
        .Where(source => !string.IsNullOrWhiteSpace(source)).Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.CurrentCultureIgnoreCase);
    public IEnumerable<LibraryRowViewModel> GamesOnDisk => _catalog.Values
        .Where(row => row.HasFiles && row.CanOpen).OrderBy(CatalogOrder);
    public IEnumerable<LibraryRowViewModel> Shortcuts => _catalog.Values.Where(row => row.CanOpen)
        .OrderBy(row => row.DisplayName, StringComparer.CurrentCultureIgnoreCase);
    public bool Contains(string collection, string key) =>
        _canonicalIdByRowKey.TryGetValue(key, out var canonical)
        && ResolveCollectionMembers(collection).Contains(canonical); 
    public string? CatalogSurfaceId => _catalogSurface?.Id;
    public ModuleSurface? CatalogSurface => _catalogSurface;

    IEnumerable<ILibraryGame> ILibraryCatalog.GamesOnDisk => GamesOnDisk;
    IEnumerable<ILibraryGame> ILibraryCatalog.Games => _catalog.Values
        .Where(row => row.CanOpen).OrderBy(CatalogOrder);
    IEnumerable<ILibraryFolder> ILibraryCatalog.Collections => Collections;
    bool ILibraryCatalog.Contains(string collection, string key) => Contains(collection, key);
    void ILibraryCatalog.ToggleFavorite(string key) => ToggleFavorite(key);
    void ILibraryCatalog.AddGames() => FindGamesCommand.Execute(null);

    void ILibraryCatalog.ShowLibrary(string? search)
    {
        SelectScopeCommand.Execute("all");
        if (search is not null)
            SearchText = search;
    }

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
    public bool DuplicateName => FindCollection(CollectionName.Trim()) is not null;
    private bool CanCreateCollection => CollectionName.Trim().Length is > 0 and <= 48 && !DuplicateName;

    private void CreateCollection()
    {
        if (!CanCreateCollection)
            return;
        var name = CollectionName.Trim();
        CollectionName = string.Empty;
        SelectScope("collection:" + name);
        _ = CompleteCreateCollectionAsync(name);
    }

    private async Task CompleteCreateCollectionAsync(string name)
    {
        if (await CreateCollectionAsync(name).ConfigureAwait(true))
            return;
        if (string.Equals(_scope, "collection:" + name, StringComparison.Ordinal))
        {
            _scope = "all";
            Project();
        }
    }

    public Task<bool> CreateCollectionAsync(string name) => RunEditAsync(async () =>
    {
        EnsureCatalog();
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is < 1 or > 48)
            throw InvalidSurfaceEdit("A collection name must be between 1 and 48 characters.");
        if (FindCollection(trimmed) is not null)
            throw InvalidSurfaceEdit("A collection with this name already exists.");
        var updated = await RequestEditAsync(new SurfaceEdit(_catalogSurface!.Id, SurfaceEditKinds.CreateCollection)
        {
            Collection = trimmed,
        }).ConfigureAwait(true);
        AcceptUpdatedSurface(updated);
        ClearEditError();
        if (_preferences.CollectionsCollapsed)
        {
            _preferences = _preferences with { CollectionsCollapsed = false };
            _save(_preferences);
            OnPropertyChanged(nameof(CollectionsExpanded));
        }
        return true;
    });

    public void DeleteCollection(string name) => _ = DeleteCollectionAsync(name);

    public Task<bool> DeleteCollectionAsync(string name) => RunEditAsync(async () =>
    {
        EnsureCatalog();
        var collection = FindCollection(name);
        if (collection is null)
            return false;
        var updated = await RequestEditAsync(new SurfaceEdit(_catalogSurface!.Id, SurfaceEditKinds.DeleteCollection)
        {
            Collection = collection.Name,
        }).ConfigureAwait(true);
        AcceptUpdatedSurface(updated);
        ClearEditError();
        if (string.Equals(_scope, "collection:" + collection.Name, StringComparison.OrdinalIgnoreCase))
        {
            _scope = "all";
            Project();
        }
        return true;
    });

    public Task<bool> RenameCollectionAsync(string name, string newName) => RunEditAsync(async () =>
    {
        EnsureCatalog();
        var collection = FindCollection(name);
        if (collection is null)
            return false;
        var trimmed = (newName ?? string.Empty).Trim();
        if (trimmed.Length is < 1 or > 48)
            throw InvalidSurfaceEdit("A collection name must be between 1 and 48 characters.");
        if (FindCollection(trimmed) is not null)
            throw InvalidSurfaceEdit("A collection with this name already exists.");
        var updated = await RequestEditAsync(new SurfaceEdit(_catalogSurface!.Id, SurfaceEditKinds.RenameCollection)
        {
            Collection = collection.Name,
            NewName = trimmed,
        }).ConfigureAwait(true);
        AcceptUpdatedSurface(updated);
        ClearEditError();
        if (string.Equals(_scope, "collection:" + collection.Name, StringComparison.OrdinalIgnoreCase))
        {
            _scope = "collection:" + trimmed;
            Project();
        }
        return true;
    });

    public void ToggleCollection(string name, string key) => _ = ToggleCollectionAsync(name, key);

    public Task<bool> ToggleCollectionAsync(string name, string key) => RunEditAsync(async () =>
    {
        EnsureCatalog();
        if (!_canonicalIdByRowKey.TryGetValue(key, out var canonical))
            return false;
        var collection = FindCollection(name);
        if (collection is null)
            return false;
        var contains = ResolveMembers(collection).Contains(canonical);
        var updated = await RequestEditAsync(new SurfaceEdit(_catalogSurface!.Id, SurfaceEditKinds.SetMember)
        {
            Collection = collection.Name,
            ItemId = canonical,
            Value = !contains,
        }).ConfigureAwait(true);
        AcceptUpdatedSurface(updated);
        ClearEditError();
        return true;
    });

    public void ToggleFavorite(string key) => _ = ToggleFavoriteAsync(key);

    public Task<bool> ToggleFavoriteAsync(string key) => RunEditAsync(async () =>
    {
        EnsureCatalog();
        if (!_canonicalIdByRowKey.TryGetValue(key, out var canonical)
            || !_entriesById.TryGetValue(canonical, out var entry))
            return false;
        var updated = await RequestEditAsync(new SurfaceEdit(_catalogSurface!.Id, SurfaceEditKinds.SetFavorite)
        {
            ItemId = canonical,
            Value = !entry.Favorite,
        }).ConfigureAwait(true);
        AcceptUpdatedSurface(updated);
        ClearEditError();
        return true;
    });

    public void TogglePin(string key) => _ = ChangePin(key);

    /// <summary>Places a pinnable game before a visible pinned game, or appends when
    /// <paramref name="beforeKey"/> is null. Returns an undo action, or null when nothing changes.</summary>
    public Action? PlacePin(string key, string? beforeKey)
    {
        if (!_catalog.TryGetValue(key, out var game) || !game.CanOpen)
            return null;
        if (string.Equals(beforeKey, key, StringComparison.Ordinal))
            return null;
        var visible = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pin in _preferences.Pins)
        {
            if (!seen.Add(pin))
                continue;
            if (_catalog.TryGetValue(pin, out var row) && row.CanOpen)
                visible.Add(pin);
        }
        if (beforeKey is not null && !visible.Contains(beforeKey, StringComparer.Ordinal))
            return null;
        var desired = visible.Where(item => !string.Equals(item, key, StringComparison.Ordinal)).ToList();
        if (beforeKey is null)
            desired.Add(key);
        else
            desired.Insert(desired.IndexOf(beforeKey), key);
        if (desired.SequenceEqual(visible, StringComparer.Ordinal))
            return null;
        var current = _preferences.Pins;
        var index = Array.IndexOf(current, key);
        var pinned = index >= 0;
        var nextKey = pinned && index + 1 < current.Length ? current[index + 1] : null;
        var undo = CapturePinUndo(key, pinned, index, nextKey);
        game.IsPinned = true;
        ApplyPinKeys(PlacePinKey(current, key, beforeKey));
        return undo;
    }

    /// <summary>Toggles pin membership for a pinnable game. Unpinning reports the stored position
    /// so undo can restore it. Returns an undo action, or null when the game cannot be pinned.</summary>
    public Action? ChangePin(string key)
    {
        if (!_catalog.TryGetValue(key, out var game) || !game.CanOpen)
            return null;
        var current = _preferences.Pins;
        var index = Array.IndexOf(current, key);
        var pinned = index >= 0;
        var nextKey = pinned && index + 1 < current.Length ? current[index + 1] : null;
        var undo = CapturePinUndo(key, pinned, index, nextKey);
        game.IsPinned = !pinned;
        string[] next;
        if (pinned)
            next = current.Where(item => !string.Equals(item, key, StringComparison.Ordinal)).ToArray();
        else
            next = [.. current, key];
        ApplyPinKeys(next);
        return undo;
    }

    private Action CapturePinUndo(string key, bool pinned, int index, string? nextKey) =>
        () => RestorePin(key, pinned, index, nextKey);

    private void RestorePin(string key, bool pinned, int index, string? nextKey)
    {
        var current = _preferences.Pins;
        var row = _catalog.GetValueOrDefault(key);
        string[] next;
        if (!pinned)
        {
            next = current.Where(item => !string.Equals(item, key, StringComparison.Ordinal)).ToArray();
            if (row is not null)
                row.IsPinned = false;
        }
        else
        {
            var without = new List<string>(current.Length + 1);
            foreach (var item in current)
            {
                if (!string.Equals(item, key, StringComparison.Ordinal))
                    without.Add(item);
            }
            var insertAt = nextKey is null ? without.Count : without.IndexOf(nextKey);
            if (nextKey is not null && insertAt < 0)
                insertAt = Math.Clamp(index, 0, without.Count);
            without.Insert(insertAt, key);
            if (row is not null)
                row.IsPinned = true;
            next = without.ToArray();
        }
        if (SamePinKeys(current, next))
            return;
        ApplyPinKeys(next);
    }

    private static string[] PlacePinKey(IReadOnlyList<string> current, string key, string? beforeKey)
    {
        var without = new List<string>(current.Count + 1);
        foreach (var item in current)
        {
            if (!string.Equals(item, key, StringComparison.Ordinal))
                without.Add(item);
        }
        var insertAt = beforeKey is null ? without.Count : without.IndexOf(beforeKey);
        if (insertAt < 0)
            insertAt = without.Count;
        without.Insert(insertAt, key);
        return without.ToArray();
    }

    private static bool SamePinKeys(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left.Count != right.Count)
            return false;
        for (var index = 0; index < left.Count; index++)
        {
            if (!string.Equals(left[index], right[index], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private void ApplyPinKeys(string[] next)
    {
        Save(_preferences with { Pins = next, PinsCollapsed = false }, project: false);
        UpdatePins();
        _pinsDirty = false;
        OnPropertyChanged(nameof(Pins));
        OnPropertyChanged(nameof(HasPins));
        OnPropertyChanged(nameof(PinsExpanded));
    }

    public void ToggleSection(bool pins)
    {
        Save(pins ? _preferences with { PinsCollapsed = PinsExpanded }
            : _preferences with { CollectionsCollapsed = CollectionsExpanded }, project: false);
        OnPropertyChanged(pins ? nameof(PinsExpanded) : nameof(CollectionsExpanded));
    }

    public void ToggleDensity() => Save(_preferences with { Dense = !Dense });
    public void ToggleCaptions() => Save(_preferences with { CaptionsBelow = !CaptionsBelow });
    public void ToggleHighlight() => Save(_preferences with { FlatGrid = HighlightRecent });
    public void SetAvailability(string availability)
    {
        if (_availability == availability)
            return;
        _availability = availability;
        Project();
    }

    public void SetSource(string? source)
    {
        SourceFilter = source;
        Project();
    }

    public void ClearRefinements()
    {
        SourceFilter = null;
        SetFilter("all");
    }

    public void SetSort(string sort, bool descending) => Save(_preferences with { Sort = sort, Descending = descending });
    public void SetFilter(string filter)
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

    private static ModuleSurface? FindCatalogSurface(IReadOnlyList<ModuleSurface>? surfaces)
    {
        if (surfaces is null)
            return null;
        foreach (var surface in surfaces)
        {
            if (surface is { Version: 1, Catalog: not null } && !string.IsNullOrWhiteSpace(surface.Id))
                return surface;
        }
        return null;
    }

    private void RebuildCatalog()
    {
        var previousCatalog = _catalog;
        var previousOrder = _catalogOrder;
        var catalog = new Dictionary<string, LibraryRowViewModel>(StringComparer.Ordinal);
        var catalogOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        _entriesById.Clear();
        _canonicalIdByRowKey.Clear();
        _canonicalByLookup.Clear();
        var installedRows = _all.Where(row => row.IsInstalled).ToArray();
        var pins = _preferences.Pins.ToHashSet(StringComparer.Ordinal);
        var surfaceCatalog = _catalogSurface?.Catalog;
        if (surfaceCatalog is null)
        {
            FavoriteCount = 0;
            var fallbackOrder = 0;
            foreach (var row in installedRows)
            {
                catalog[row.Key] = ReuseOrCreateRow(
                    row,
                    previousCatalog,
                    favorite: false,
                    pinned: pins.Contains(row.Key));
                catalogOrder[row.Key] = fallbackOrder++;
            }
            _catalog = catalog;
            _catalogOrder = catalogOrder;
            _catalogDirty |= CatalogChanged(previousCatalog, previousOrder, catalog, catalogOrder);
            _favoritesDirty |= FavoritesChanged(previousCatalog, catalog);
            UpdatePins();
            return;
        }

        var entries = new List<SurfaceGame>(surfaceCatalog.Games.Count);
        foreach (var entry in surfaceCatalog.Games)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.GameId))
                continue;
            if (!_entriesById.TryAdd(entry.Id, entry))
                continue;
            entries.Add(entry);
        }
        foreach (var entry in entries)
            RegisterLookup(entry.Id, entry.Id);
        foreach (var entry in entries)
            RegisterLookup(entry.GameId, entry.Id);
        foreach (var entry in entries)
        {
            if (entry.Aliases is null)
                continue;
            foreach (var alias in entry.Aliases)
                RegisterLookup(alias, entry.Id);
        }

        var index = new RowIndex();
        foreach (var row in installedRows)
            index.Add(row);

        foreach (var entry in entries)
        {
            var primary = FindRow(entry, index, installedRows, used: null);
            if (primary is not null)
                MapRowLookup(primary, entry.Id);
        }

        var usedRows = new HashSet<string>(StringComparer.Ordinal);
        var favoriteCount = 0;
        var catalogIndex = 0;
        foreach (var entry in entries)
        {
            if (entry.Hidden)
                continue;
            var row = FindRow(entry, index, installedRows, usedRows);
            if (row is null)
                continue;
            var card = OverrideCard(row.Game, entry);
            catalog[row.Key] = ReuseOrCreateRow(
                row,
                previousCatalog,
                entry.Favorite,
                pins.Contains(row.Key),
                entry.Title,
                card,
                entry.Id);
            _canonicalIdByRowKey[row.Key] = entry.Id;
            catalogOrder[row.Key] = catalogIndex++;
            RegisterLookup(row.Key, entry.Id);
            usedRows.Add(row.Key);
            if (entry.Favorite)
                favoriteCount++;
        }
        _catalog = catalog;
        _catalogOrder = catalogOrder;
        FavoriteCount = favoriteCount;
        _catalogDirty |= CatalogChanged(previousCatalog, previousOrder, catalog, catalogOrder);
        _favoritesDirty |= FavoritesChanged(previousCatalog, catalog);
        UpdatePins();
    }

    private LibraryRowViewModel ReuseOrCreateRow(
        LibraryGameRow row,
        Dictionary<string, LibraryRowViewModel> previous,
        bool favorite,
        bool pinned,
        string? displayName = null,
        Re.Product.Api.GameCard? card = null,
        string? surfaceEntryId = null)
    {
        var resolvedName = string.IsNullOrWhiteSpace(displayName) ? row.DisplayName : displayName;
        var resolvedCard = card ?? row.Game;
        if (previous.TryGetValue(row.Key, out var existing)
            && existing.IsInstalled == row.IsInstalled
            && existing.CanOpen == (resolvedCard is not null)
            && existing.CanInstall == (row.IsAvailable && row.Offer is not null)
            && existing.NavigationId == (resolvedCard?.GameId ?? row.NavigationGameId)
            && existing.DisplayName == resolvedName && existing.SurfaceEntryId == surfaceEntryId
            && Equals(existing.Artwork, resolvedCard?.Image)
            && Equals(existing.Card?.Branding, resolvedCard?.Branding))
        {
            // A fresh overview replaces DTOs, not the visual identity of every tile.
            _favoritesDirty |= existing.IsFavorite != favorite;
            _catalogDirty |= !ReferenceEquals(existing.CoreRow, row) || existing.IsPinned != pinned
                || existing.IsFavorite != favorite || !Equals(existing.Card, resolvedCard);
            existing.IsFavorite = favorite;
            existing.IsPinned = pinned;
            existing.Refresh(row, resolvedCard);
            return existing;
        }
        return new LibraryRowViewModel(
            row,
            _openRow,
            _install,
            favorite,
            pinned,
            resolvedName,
            resolvedCard,
            surfaceEntryId);
    }

    private static bool CatalogChanged(
        Dictionary<string, LibraryRowViewModel> previous,
        Dictionary<string, int> previousOrder,
        Dictionary<string, LibraryRowViewModel> next,
        Dictionary<string, int> nextOrder)
    {
        if (previous.Count != next.Count)
            return true;
        foreach (var (key, row) in next)
        {
            if (!previous.TryGetValue(key, out var old) || !ReferenceEquals(old, row)
                || previousOrder[key] != nextOrder[key])
                return true;
        }
        return false;
    }

    private static bool FavoritesChanged(
        Dictionary<string, LibraryRowViewModel> previous,
        Dictionary<string, LibraryRowViewModel> next)
    {
        foreach (var row in previous.Values)
        {
            var stillFavorite = next.TryGetValue(row.Key, out var replacement)
                && replacement.IsFavorite;
            if (row.IsFavorite != stillFavorite)
                return true;
        }
        foreach (var row in next.Values)
        {
            if (row.IsFavorite && !previous.ContainsKey(row.Key))
                return true;
        }
        return false;
    }

    private static Re.Product.Api.GameCard? OverrideCard(Re.Product.Api.GameCard? card, SurfaceGame entry)
    {
        if (card is null)
            return null;
        var image = entry.Image ?? card.Image;
        var branding = entry.Branding ?? card.Branding;
        if (ReferenceEquals(image, card.Image) && ReferenceEquals(branding, card.Branding))
            return card;
        return card with { Image = image, Branding = branding };
    }

    private void UpdatePins()
    {
        var next = _preferences.Pins.Select(key => _catalog.GetValueOrDefault(key))
            .OfType<LibraryRowViewModel>().Where(item => item.CanOpen).ToArray();
        if (SameRows(Pins, next))
            return;
        Pins = next;
        _pinsDirty = true;
    }

    private static bool SameRows<T>(IReadOnlyList<T> left, IReadOnlyList<T> right)
        where T : class
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left.Count != right.Count)
            return false;
        for (var index = 0; index < left.Count; index++)
        {
            if (!ReferenceEquals(left[index], right[index]))
                return false;
        }
        return true;
    }

    private static LibraryGameRow? FindRow(
        SurfaceGame entry,
        RowIndex index,
        IReadOnlyList<LibraryGameRow> installedRows,
        HashSet<string>? used)
    {
        LibraryGameRow? Pick(IEnumerable<LibraryGameRow> rows)
        {
            foreach (var row in rows)
            {
                if (used is null || !used.Contains(row.Key))
                    return row;
            }
            return null;
        }

        var tokens = new List<string>(2 + (entry.Aliases?.Count ?? 0));
        void AddToken(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                tokens.Add(value.Trim());
        }
        AddToken(entry.GameId);
        if (entry.Aliases is not null)
        {
            foreach (var alias in entry.Aliases)
                AddToken(alias);
        }
        AddToken(entry.Id);

        foreach (var token in tokens)
        {
            if (index.TryGet(token, out var rows))
            {
                var row = Pick(rows);
                if (row is not null)
                    return row;
            }
            if (index.TryGet("game:" + token, out rows))
            {
                var row = Pick(rows);
                if (row is not null)
                    return row;
            }
            if (index.TryGet("offer:" + token, out rows))
            {
                var row = Pick(rows);
                if (row is not null)
                    return row;
            }
        }
        foreach (var token in tokens)
        {
            foreach (var row in installedRows)
            {
                if (used is not null && used.Contains(row.Key))
                    continue;
                if (GameIdAliases.Matches(token, row.GameId)
                    || GameIdAliases.Matches(token, row.NavigationGameId)
                    || GameIdAliases.Matches(token, row.Game?.GameId)
                    || GameIdAliases.Matches(token, row.OfferId))
                {
                    return row;
                }
            }
        }
        return null;
    }

    private void MapRowLookup(LibraryGameRow row, string canonical)
    {
        RegisterLookup(row.Key, canonical);
        RegisterLookup(row.GameId, canonical);
        RegisterLookup(row.NavigationGameId, canonical);
        RegisterLookup(row.OfferId, canonical);
        RegisterLookup(row.Game?.GameId, canonical);
    }

    private void RegisterLookup(string? token, string canonical)
    {
        if (string.IsNullOrWhiteSpace(token))
            return;
        _canonicalByLookup.TryAdd(token.Trim(), canonical);
    }

    private bool TryResolveLegacyToken(string token, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(token))
            return false;
        var trimmed = token.Trim();
        if (_entriesById.ContainsKey(trimmed))
        {
            canonical = trimmed;
            return true;
        }
        if (_canonicalIdByRowKey.TryGetValue(trimmed, out var byRow)
            || _canonicalByLookup.TryGetValue(trimmed, out byRow))
        {
            canonical = byRow;
            return true;
        }
        foreach (var entry in _entriesById.Values)
        {
            if (!EntryMatchesToken(entry, trimmed))
                continue;
            canonical = entry.Id;
            return true;
        }
        return false;
    }

    private static bool EntryMatchesToken(SurfaceGame entry, string token)
    {
        if (string.Equals(entry.Id, token, StringComparison.Ordinal)
            || string.Equals(entry.GameId, token, StringComparison.Ordinal))
            return true;
        if (entry.Aliases is not null)
        {
            foreach (var alias in entry.Aliases)
            {
                if (string.Equals(alias, token, StringComparison.Ordinal))
                    return true;
            }
        }
        if (string.Equals(entry.Id, token, StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry.GameId, token, StringComparison.OrdinalIgnoreCase)
            || GameIdAliases.Matches(entry.GameId, token))
            return true;
        if (entry.Aliases is not null)
        {
            foreach (var alias in entry.Aliases)
            {
                if (string.Equals(alias, token, StringComparison.OrdinalIgnoreCase)
                    || GameIdAliases.Matches(alias, token))
                    return true;
            }
        }
        return false;
    }

    private SurfaceCollection? FindCollection(string? name)
    {
        var catalog = _catalogSurface?.Catalog;
        if (catalog is null || string.IsNullOrWhiteSpace(name))
            return null;
        foreach (var collection in catalog.Collections)
        {
            if (collection is not null && string.Equals(collection.Name, name, StringComparison.OrdinalIgnoreCase))
                return collection;
        }
        return null;
    }

    private HashSet<string> ResolveCollectionMembers(string name)
    {
        var collection = FindCollection(name);
        return collection is null ? new HashSet<string>(StringComparer.Ordinal) : ResolveMembers(collection);
    }

    private HashSet<string> ResolveMembers(SurfaceCollection collection)
    {
        var members = new HashSet<string>(StringComparer.Ordinal);
        if (collection.Members is null)
            return members;
        foreach (var raw in collection.Members)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var member = raw.Trim();
            if (_entriesById.ContainsKey(member))
            {
                members.Add(member);
                continue;
            }
            if (TryResolveLegacyToken(member, out var canonical))
            {
                members.Add(canonical);
                continue;
            }
            members.Add(member);
        }
        return members;
    }

    private string MapLegacyToken(string rawToken)
    {
        var trimmed = rawToken.Trim();
        if (trimmed.Length == 0)
            return rawToken;
        if (_entriesById.ContainsKey(trimmed))
            return trimmed;
        if (TryResolveLegacyToken(trimmed, out var canonical))
            return canonical;
        const string prefix = "game:";
        if (trimmed.StartsWith(prefix, StringComparison.Ordinal))
        {
            var remainder = trimmed[prefix.Length..].Trim();
            if (remainder.Length == 0)
                return trimmed;
            if (_entriesById.ContainsKey(remainder))
                return remainder;
            if (TryResolveLegacyToken(remainder, out canonical))
                return canonical;
            return remainder;
        }
        return trimmed;
    }

    private string[] MapLegacyTokens(IReadOnlyList<string>? tokens)
    {
        if (tokens is null || tokens.Count == 0)
            return [];
        var output = new List<string>(tokens.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in tokens)
        {
            if (string.IsNullOrWhiteSpace(token))
                continue;
            var mapped = MapLegacyToken(token);
            if (mapped.Length != 0 && seen.Add(mapped))
                output.Add(mapped);
        }
        return output.ToArray();
    }

    private static bool HasLegacyData(LibraryPreferences preferences) =>
        preferences.Favorites is { Length: > 0 }
        || preferences.Collections is { Count: > 0 };

    private string LegacyMigrationSignature()
    {
        var favorites = _preferences.Favorites is { Length: > 0 } value
            ? string.Join('\u001f', value)
            : string.Empty;
        var collections = _preferences.Collections is { Count: > 0 } folders
            ? string.Join('\u001e', folders.Select(pair =>
                pair.Key + "\u001d" + string.Join('\u001f', pair.Value ?? [])))
            : string.Empty;
        var surface = _catalogSurface;
        var entries = surface?.Catalog is { } catalog
            ? string.Join('\u001c', catalog.Games
                .Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Id))
                .Select(entry => entry.Id + ":" + entry.GameId + ":" + string.Join(',', entry.Aliases ?? [])))
            : string.Empty;
        return $"{surface?.Id}|{surface?.Version}|{entries}|{favorites}|{collections}";
    }

    private void ScheduleLegacyMigration()
    {
        if (!_core.HasLoaded
            || _catalogSurface?.Catalog is null
            || !HasLegacyData(_preferences)
            || _migrationQueued)
            return;
        var signature = LegacyMigrationSignature();
        if (string.Equals(_migrationAttemptedSignature, signature, StringComparison.Ordinal))
            return;
        _migrationAttemptedSignature = signature;
        _migrationQueued = true;
        _ = RunMigrationAsync();
    }

    private async Task RunMigrationAsync()
    {
        try
        {
            await MigrateLegacyAsync().ConfigureAwait(true);
        }
        finally
        {
            _migrationQueued = false;
        }
    }

    private Task<bool> MigrateLegacyAsync() => RunEditAsync(async () =>
    {
        EnsureCatalog();
        if (!HasLegacyData(_preferences))
            return true;
        var edit = new SurfaceEdit(_catalogSurface!.Id, SurfaceEditKinds.Import)
        {
            Favorites = _preferences.Favorites is { Length: > 0 } favorites
                ? MapLegacyTokens(favorites)
                : null,
            Collections = _preferences.Collections is { Count: > 0 } collections
                ? collections.Select(pair => new SurfaceCollection(pair.Key, MapLegacyTokens(pair.Value))).ToArray()
                : null,
        };
        var updated = await RequestEditAsync(edit).ConfigureAwait(true);
        if (!MigrationApplied(updated, edit.Favorites, edit.Collections))
            throw InvalidSurfaceEdit("The catalog did not accept the legacy import.");
        AcceptUpdatedSurface(updated);
        ClearEditError();
        var cleared = _preferences with { Favorites = null, Collections = null };
        _preferences = cleared;
        _save(cleared);
        return true;
    });

    private static bool MigrationApplied(
        ModuleSurface updated,
        IReadOnlyList<string>? favorites,
        IReadOnlyList<SurfaceCollection>? collections)
    {
        if (updated.Catalog is not { } catalog)
            return false;
        if (favorites is { Count: > 0 })
        {
            var byId = new Dictionary<string, SurfaceGame>(StringComparer.Ordinal);
            foreach (var game in catalog.Games)
            {
                if (game is not null && !string.IsNullOrWhiteSpace(game.Id))
                    byId.TryAdd(game.Id, game);
            }
            foreach (var favorite in favorites)
            {
                if (byId.TryGetValue(favorite, out var game) && !game.Favorite)
                    return false;
            }
        }
        if (collections is { Count: > 0 })
        {
            foreach (var incoming in collections)
            {
                SurfaceCollection? stored = null;
                foreach (var candidate in catalog.Collections)
                {
                    if (candidate is not null
                        && string.Equals(candidate.Name, incoming.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        stored = candidate;
                        break;
                    }
                }
                if (stored is null)
                    return false;
                foreach (var member in incoming.Members)
                {
                    if (!stored.Members.Contains(member, StringComparer.Ordinal))
                        return false;
                }
            }
        }
        return true;
    }

    private void EnsureCatalog()
    {
        if (_catalogSurface?.Catalog is not null)
            return;
        throw new ApiException(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            "The library catalog surface is unavailable.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["capability"] = "library.catalog",
            }));
    }

    private Task<ModuleSurface> RequestEditAsync(SurfaceEdit edit) =>
        _core.EditSurfaceAsync(edit, default);

    private static ApiException InvalidSurfaceEdit(string message) =>
        new(new ApiError(SurfaceErrorCodes.SurfaceEditRejected, message));

    private void AcceptUpdatedSurface(ModuleSurface updated)
    {
        if (updated is null
            || updated.Version != 1
            || updated.Catalog is null
            || _catalogSurface is null
            || !string.Equals(updated.Id, _catalogSurface.Id, StringComparison.Ordinal))
        {
            throw new ApiException(new ApiError(
                SurfaceErrorCodes.SurfaceInvalid,
                "The catalog edit returned an invalid surface snapshot."));
        }
        var previousCatalog = _catalogSurface.Catalog;
        _catalogSurface = updated;
        _coreCatalogSurface = updated;
        _surfaceInitialized = true;
        if (previousCatalog is not null
            && CatalogGamesMetadataEqual(previousCatalog.Games, updated.Catalog.Games))
        {
            ApplyFavoriteAndCollectionChanges(previousCatalog, updated.Catalog);
            return;
        }
        RebuildCatalog();
        Project();
    }

    private void ApplyFavoriteAndCollectionChanges(SurfaceCatalog previous, SurfaceCatalog next)
    {
        var favoritesChanged = false;
        for (var index = 0; index < previous.Games.Count; index++)
        {
            if (previous.Games[index]?.Favorite != next.Games[index]?.Favorite)
            {
                favoritesChanged = true;
                break;
            }
        }
        _entriesById.Clear();
        foreach (var entry in next.Games)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.GameId))
                continue;
            _entriesById.TryAdd(entry.Id, entry);
        }
        var collectionsChanged = !SurfaceCollectionsEqual(previous.Collections, next.Collections);
        var currentCollectionChanged = collectionsChanged && InCollection
            && CollectionMembershipChanged(previous.Collections, next.Collections, Title);
        if (favoritesChanged)
            ApplyFavorites(next.Games);
        if (collectionsChanged)
            UpdateCollections();
        if ((favoritesChanged && FavoritesSelected) || currentCollectionChanged)
        {
            Project();
        }
        else if (favoritesChanged)
        {
            _favoritesDirty = false;
            OnPropertyChanged(nameof(FavoriteCount));
            OnAllPropertiesChanged();
        }
        if (collectionsChanged)
            OnPropertyChanged(nameof(EmptyMessage));
    }

    private void ApplyFavorites(IReadOnlyList<SurfaceGame> games)
    {
        var favorites = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in games)
        {
            if (entry is not null && entry.Favorite)
                favorites.Add(entry.Id);
        }
        var count = 0;
        foreach (var row in _catalog.Values)
        {
            var favorite = row.SurfaceEntryId is { } id && favorites.Contains(id);
            if (row.IsFavorite != favorite)
            {
                row.IsFavorite = favorite;
                _favoritesDirty = true;
            }
            if (row.IsFavorite)
                count++;
        }
        FavoriteCount = count;
    }

    private static bool CatalogGamesMetadataEqual(IReadOnlyList<SurfaceGame> left, IReadOnlyList<SurfaceGame> right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null || left.Count != right.Count)
            return false;
        for (var index = 0; index < left.Count; index++)
        {
            var a = left[index];
            var b = right[index];
            if (a is null || b is null)
            {
                if (!ReferenceEquals(a, b))
                    return false;
                continue;
            }
            if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal)
                || !string.Equals(a.GameId, b.GameId, StringComparison.Ordinal)
                || !string.Equals(a.Title, b.Title, StringComparison.Ordinal)
                || a.Hidden != b.Hidden
                || !AliasesEqual(a.Aliases, b.Aliases)
                || !Equals(a.Image, b.Image)
                || !Equals(a.Branding, b.Branding))
                return false;
        }
        return true;
    }

    private static bool AliasesEqual(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
            return false;
        for (var index = 0; index < leftCount; index++)
        {
            if (!string.Equals(left![index], right![index], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static bool SurfaceCollectionsEqual(IReadOnlyList<SurfaceCollection>? left, IReadOnlyList<SurfaceCollection>? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
            return false;
        for (var index = 0; index < leftCount; index++)
        {
            var a = left![index];
            var b = right![index];
            if (a is null || b is null)
            {
                if (!ReferenceEquals(a, b))
                    return false;
                continue;
            }
            if (!string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                || !AliasesEqual(a.Members, b.Members))
                return false;
        }
        return true;
    }

    private bool CollectionMembershipChanged(
        IReadOnlyList<SurfaceCollection> previous,
        IReadOnlyList<SurfaceCollection> next,
        string collection)
    {
        SurfaceCollection? oldCollection = null, newCollection = null;
        foreach (var item in previous)
        {
            if (item is not null && string.Equals(item.Name, collection, StringComparison.OrdinalIgnoreCase))
            {
                oldCollection = item;
                break;
            }
        }
        foreach (var item in next)
        {
            if (item is not null && string.Equals(item.Name, collection, StringComparison.OrdinalIgnoreCase))
            {
                newCollection = item;
                break;
            }
        }
        if (oldCollection is null || newCollection is null)
            return oldCollection is not null || newCollection is not null;
        return !ResolveMembers(oldCollection).SetEquals(ResolveMembers(newCollection));
    }

    private bool UpdateCollections()
    {
        var catalog = _catalogSurface?.Catalog;
        LibraryCollection[] next = catalog is null
            ? []
            : catalog.Collections
                .Where(collection => collection is not null)
                .Select(collection =>
                {
                    var members = ResolveMembers(collection);
                    var count = _catalog.Values.Count(row => row.SurfaceEntryId is { } id && members.Contains(id));
                    return new LibraryCollection(collection.Name, count, _scope == "collection:" + collection.Name);
                })
                .ToArray();
        if (Collections.Count == next.Length && Collections.SequenceEqual(next))
            return false;
        Collections = next;
        OnPropertyChanged(nameof(Collections));
        OnPropertyChanged(nameof(DuplicateName));
        CreateCollectionCommand.RaiseCanExecuteChanged();
        return true;
    }

    private bool InScope(LibraryRowViewModel row, HashSet<string>? members) =>
        (!FavoritesSelected || row.IsFavorite)
        && (!RecentSelected || row.LastPlayed.HasValue)
        && (members is null || (row.SurfaceEntryId is { } id && members.Contains(id)));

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

    private int CatalogOrder(LibraryRowViewModel row) =>
        _catalogOrder.TryGetValue(row.Key, out var order) ? order : int.MaxValue;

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

    private void Project()
    {
        UpdateCollections();
        var members = InCollection ? ResolveCollectionMembers(Title) : null;
        ScopeCount = AllSelected ? Total : FavoritesSelected ? FavoriteCount :
            RecentSelected ? _catalog.Values.Count(row => row.LastPlayed.HasValue) :
            _catalog.Values.Count(row => row.SurfaceEntryId is { } id && members!.Contains(id));
        var rows = VisibleRows(members);
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var next = Sort switch
        {
            "recent" => (Descending ? rows.OrderByDescending(row => row.LastPlayed) : rows.OrderBy(row => row.LastPlayed))
                .ThenBy(CatalogOrder).ToArray(),
            "time" => (Descending ? rows.OrderByDescending(row => row.Seconds) : rows.OrderBy(row => row.Seconds))
                .ThenBy(CatalogOrder).ToArray(),
            _ => (Descending ? rows.OrderByDescending(row => row.DisplayName, comparer) : rows.OrderBy(row => row.DisplayName, comparer))
                .ThenBy(CatalogOrder).ToArray(),
        };
        var installedChanged = !SameRows(_installed, next);
        if (installedChanged)
            _installed = next;
        HighlightCount = 0;
        if (CanHighlight && HighlightRecent)
        {
            while (HighlightCount < Math.Min(8, _installed.Length) && _installed[HighlightCount].LastPlayed.HasValue)
                HighlightCount++;
        }
        HasInstalledGames = _installed.Length > 0;
        IsEmpty = _core.IsInstalledEmpty || (_catalogSurface is not null && _catalog.Count == 0);
        HasNoMatches = HasLoaded && !IsEmpty && !HasInstalledGames && _catalog.Count > 0;
        var favoritesChanged = _favoritesDirty;
        _favoritesDirty = false;
        var pinsChanged = _pinsDirty;
        _pinsDirty = false;
        var catalogChanged = _catalogDirty;
        _catalogDirty = false;
        if (installedChanged || catalogChanged)
            OnPropertyChanged(nameof(InstalledGames));
        if (pinsChanged)
        {
            OnPropertyChanged(nameof(Pins));
            OnPropertyChanged(nameof(HasPins));
        }
        if (favoritesChanged)
            OnPropertyChanged(nameof(FavoriteCount));
        OnAllPropertiesChanged();
    }

    private void SetEditPending(int pending)
    {
        if (_pendingEdits == pending)
            return;
        _pendingEdits = pending;
        OnPropertyChanged(nameof(IsEditPending));
    }

    private Task<bool> RunEditAsync(Func<Task<bool>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var previous = _editTail;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _editTail = gate.Task;
        SetEditPending(_pendingEdits + 1);
        return ExecuteAsync(previous, gate, operation);

        async Task<bool> ExecuteAsync(Task wait, TaskCompletionSource completion, Func<Task<bool>> run)
        {
            var result = false;
            try
            {
                await wait.ConfigureAwait(true);
                result = await run().ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                _editError = ErrorPresenter.Present(exception);
                Error = _errorFactory(_editError);
                await _reportError(exception).ConfigureAwait(true);
                result = false;
            }
            finally
            {
                SetEditPending(_pendingEdits - 1);
                if (_pendingEdits == 0)
                    Refresh();
                completion.TrySetResult();
            }
            return result;
        }
    }

    private void ClearEditError()
    {
        if (_editError is null)
            return;
        _editError = null;
        Error = _errorFactory(_core.Error);
    }

    private sealed class RowIndex
    {
        private readonly Dictionary<string, List<LibraryGameRow>> _rows = new(StringComparer.Ordinal);

        public void Add(LibraryGameRow row)
        {
            AddToken(row.Key, row);
            AddToken(row.GameId, row);
            AddToken(row.NavigationGameId, row);
            AddToken(row.OfferId, row);
            AddToken(row.Game?.GameId, row);
        }

        public bool TryGet(string token, out List<LibraryGameRow> rows)
        {
            if (_rows.TryGetValue(token, out var found))
            {
                rows = found;
                return true;
            }
            rows = [];
            return false;
        }

        private void AddToken(string? token, LibraryGameRow row)
        {
            if (string.IsNullOrWhiteSpace(token))
                return;
            var key = token.Trim();
            if (!_rows.TryGetValue(key, out var list))
            {
                list = [];
                _rows.Add(key, list);
            }
            if (!list.Contains(row))
                list.Add(row);
        }
    }
}
