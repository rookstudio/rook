using System.Globalization;
using System.Windows.Input;
using Re.Product;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.Preferences;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One library/discover row projected for the UI thread. Actions only forward intent to
/// Core; installing still goes through the plan/consent dialog owned by
/// <c>ShellWindowViewModel</c>.</summary>
public sealed class LibraryRowViewModel : ObservableObject
{
    /// <summary>Creates a row projection with its Open/Install commands.</summary>
    public LibraryRowViewModel(
        LibraryGameRow row,
        Func<LibraryGameRow, bool> openRow,
        Action<string> requestInstall,
        bool favorite = false,
        bool pinned = false)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(openRow);
        ArgumentNullException.ThrowIfNull(requestInstall);
        Key = row.Key;
        Card = row.Game;
        NavigationId = row.NavigationGameId;
        DisplayName = row.DisplayName;
        Summary = row.Summary ?? string.Empty;
        _favorite = favorite;
        _pinned = pinned;
        IsReady = row.Game?.Ready == true;
        HasUpdate = row.UpdateAvailable;
        LastPlayed = row.Game?.Stats?.LastPlayedAt;
        Seconds = row.Game?.Stats?.TotalSeconds ?? 0;
        HasFiles = row.Game?.InstallState is LauncherGameInstallState.Installed
            or LauncherGameInstallState.UpdatePending or LauncherGameInstallState.FilesCorrupt;
        NeedsDownload = row.Game?.InstallState == LauncherGameInstallState.NotInstalled;
        Status = row.Game switch
        {
            null => row.IsAvailable ? "Available" : "Module only",
            { Stats.Running: true } => "Running",
            { InstallState: LauncherGameInstallState.NotInstalled } => "Not installed",
            { InstallState: LauncherGameInstallState.Queued } => "Queued",
            { InstallState: LauncherGameInstallState.Installing } => "Installing",
            { InstallState: LauncherGameInstallState.FilesCorrupt } => "Repair needed",
            { InstallState: LauncherGameInstallState.UpdatePending } => "Update pending",
            { Ready: true } => "Ready",
            _ => "Setup needed",
        };
        Artwork = row.Game?.Image;
        Source = row.Game?.OwningStore ?? row.Game?.Source;
        var instance = row.Game?.Instances.FirstOrDefault(item => item.Selected);
        Detail = instance?.Name ?? Source ?? row.InstalledVersion ?? row.OfferedVersion ?? Status;
        Caption = row.Game?.Stats?.Running == true || (!IsReady && !NeedsDownload) ? Status : Detail;
        IsInstalled = row.IsInstalled;
        IsAvailable = row.IsAvailable;
        IsSuggested = row.Suggested;
        SuggestedText = row.Suggested && row.MatchedTriggers.Count > 0
            ? "Suggested: " + string.Join(", ", row.MatchedTriggers)
            : string.Empty;
        TagsText = row.Tags.Count == 0 ? string.Empty : "Tags: " + string.Join(", ", row.Tags);
        VersionText = row.IsInstalled
            ? row.InstalledVersion is { Length: > 0 } installed
                ? $"Module {installed}"
                : string.Empty
            : row.OfferedVersion is { Length: > 0 } offered
                ? $"Version {offered}"
                : string.Empty;
        CanOpen = row.Game is not null;
        CanInstall = row.IsAvailable && row.Offer is not null;
        OpenCommand = new RelayCommand(() => _ = openRow(row), () => CanOpen);
        InstallCommand = new RelayCommand(() => requestInstall(row.Key), () => CanInstall);
    }

    /// <summary>Stable Core row key.</summary>
    public string Key { get; }

    internal string? NavigationId { get; }
    internal Re.Product.Api.GameCard? Card { get; }
    /// <summary>Whether the play ledger reports a live session.</summary>
    public bool Running => Card?.Stats?.Running == true;
    private bool _current;
    /// <summary>Whether this shortcut represents the active game workspace.</summary>
    public bool IsCurrent
    {
        get => _current;
        internal set => SetProperty(ref _current, value);
    }

    /// <summary>Display name.</summary>
    public string DisplayName { get; }

    /// <summary>Local artwork supplied by the game card.</summary>
    public Re.Vocab.Core.ImageRef? Artwork { get; }
    private bool _favorite;
    private bool _pinned;

    /// <summary>True for a favorite in this profile.</summary>
    public bool IsFavorite
    {
        get => _favorite;
        internal set => SetProperty(ref _favorite, value);
    }

    /// <summary>True for a sidebar shortcut.</summary>
    public bool IsPinned
    {
        get => _pinned;
        internal set => SetProperty(ref _pinned, value);
    }

    /// <summary>Game files are present, independent of the installed module and readiness.</summary>
    public bool HasFiles { get; }
    /// <summary>Only the explicit not-installed state is evidence that files are missing.</summary>
    public bool NeedsDownload { get; }
    /// <summary>Store or provider for the source filter, not an instance name.</summary>
    public string? Source { get; }
    /// <summary>Selected instance or source, with active sessions and setup issues taking priority.</summary>
    public string Caption { get; }
    /// <summary>Readiness independent of installed module state.</summary>
    public bool IsReady { get; }
    /// <summary>Available update for the associated module.</summary>
    public bool HasUpdate { get; }
    /// <summary>Card readiness or offer-only status.</summary>
    public string Status { get; }
    /// <summary>Source or version for compact rows.</summary>
    public string Detail { get; }
    /// <summary>Last recorded session, if any.</summary>
    public DateTimeOffset? LastPlayed { get; }
    /// <summary>Play time from the ledger.</summary>
    public long Seconds { get; }
    /// <summary>Compact duration for a card.</summary>
    public string PlayTime => Seconds switch
    {
        <= 0 => "0 h",
        < 60 => "<1 min",
        < 3600 => $"{Seconds / 60} min",
        _ => $"{Seconds / 3600d:0.#} h",
    };
    /// <summary>Local date for the last session.</summary>
    public string PlayedDate => LastPlayed?.LocalDateTime.ToString("d", CultureInfo.CurrentCulture) ?? "—";

    /// <summary>Compact local calendar distance, independent of daylight saving changes.</summary>
    public string WhenPlayed => LastPlayed is not { } last ? "Never played" :
        (DateTime.Today - last.LocalDateTime.Date).Days switch
        {
            <= 0 => "Today",
            1 => "Yesterday",
            7 => "A week ago",
            var days and < 30 => $"{days} days ago",
            _ => "Over a month ago",
        };

    /// <summary>Summary text.</summary>
    public string Summary { get; }

    /// <summary>Installed/offered version label.</summary>
    public string VersionText { get; }

    /// <summary>Whether the row belongs to the installed partition.</summary>
    public bool IsInstalled { get; }

    /// <summary>Whether the row belongs to the available partition.</summary>
    public bool IsAvailable { get; }

    /// <summary>Whether a detected host application suggested this offer.</summary>
    public bool IsSuggested { get; }

    /// <summary>Human-readable suggestion reason.</summary>
    public string SuggestedText { get; }

    /// <summary>Offer tags text.</summary>
    public string TagsText { get; }

    /// <summary>Whether the row can navigate to a game workspace.</summary>
    public bool CanOpen { get; }

    /// <summary>Whether the row can request a module install.</summary>
    public bool CanInstall { get; }

    /// <summary>Whether summary text is non-empty.</summary>
    public bool HasSummary => Summary.Length > 0;

    /// <summary>Whether suggestion text is present.</summary>
    public bool HasSuggestedText => SuggestedText.Length > 0;

    /// <summary>Whether tags text is present.</summary>
    public bool HasTagsText => TagsText.Length > 0;

    /// <summary>Open command.</summary>
    public ICommand OpenCommand { get; }

    /// <summary>Install command.</summary>
    public ICommand InstallCommand { get; }
}

/// <summary>UI-thread adapter for the installed-only Library surface. It projects installed rows,
/// forwards the installed search and refresh to Core, exposes Core's bounded "Found in Discover"
/// secondary matches for non-empty searches, and navigates to Discover through the shell route
/// command. It never projects the available registry catalog by default.</summary>
public sealed partial class LibraryScreenViewModel : ObservableObject
{
    private readonly LibraryViewModel _core;
    private readonly Func<LibraryGameRow, bool> _openRow;
    private readonly Func<Task> _refreshRoute;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private LibraryRowViewModel[] _installed = [];
    private IReadOnlyList<LibraryRowViewModel> _discoverMatches = [];
    private ErrorViewModel? _error;
    private string _searchText = string.Empty;
    private string _snapshotStamp = string.Empty;
    private bool _hasLoaded;
    private bool _isLoading;
    private bool _isInitialLoading;
    private bool _isRefreshing;
    private bool _isEmpty;
    private bool _hasNoMatches;
    private bool _hasInstalledGames;
    private bool _hasDiscoverMatches;

    /// <summary>Creates the library adapter.</summary>
    public LibraryScreenViewModel(
        LibraryViewModel core,
        Func<LibraryGameRow, bool> openRow,
        Action<string> findGames,
        Action showLibrary,
        LibraryPreferences preferences,
        Action<LibraryPreferences> save,
        Func<Task> refreshRoute,
        Action requestRefresh,
        Func<Exception, Task> reportError,
        Func<PresentedError?, ErrorViewModel?> errorFactory)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(openRow);
        ArgumentNullException.ThrowIfNull(findGames);
        ArgumentNullException.ThrowIfNull(refreshRoute);
        ArgumentNullException.ThrowIfNull(requestRefresh);
        ArgumentNullException.ThrowIfNull(reportError);
        ArgumentNullException.ThrowIfNull(errorFactory);
        _core = core;
        _openRow = openRow;
        _showLibrary = showLibrary;
        _preferences = preferences;
        _save = save;
        _install = key => _ = _core.RequestInstall(key);
        _refreshRoute = refreshRoute;
        _requestRefresh = requestRefresh;
        _reportError = reportError;
        _errorFactory = errorFactory;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        FindGamesCommand = new RelayCommand(() => findGames(SearchText));
        SelectScopeCommand = new RelayCommand(value => SelectScope(value as string ?? "all"));
        LayoutCommand = new RelayCommand(value => SetLayout(value as string));
        ResetCommand = new RelayCommand(ResetFilters);
        CreateCollectionCommand = new RelayCommand(CreateCollection, () => CanCreateCollection);
        Refresh();
    }

    /// <summary>In-library rows after the current scope, search and filters.</summary>
    public IReadOnlyList<LibraryRowViewModel> InstalledGames => _installed;

    internal ArraySegment<LibraryRowViewModel> Band(int start, int count) => new(_installed, start, count);

    /// <summary>Bounded available offers matching a non-empty Library search, projected for the
    /// secondary "Found in Discover" block. Empty when the search is empty.</summary>
    public IReadOnlyList<LibraryRowViewModel> DiscoverMatches
    {
        get => _discoverMatches;
        private set
        {
            if (SetProperty(ref _discoverMatches, value))
                HasDiscoverMatches = value.Count > 0;
        }
    }

    /// <summary>Whether the Library search matched any available Discover offer.</summary>
    public bool HasDiscoverMatches
    {
        get => _hasDiscoverMatches;
        private set => SetProperty(ref _hasDiscoverMatches, value);
    }

    /// <summary>Search expression for installed games; writes immediately filter Core's installed
    /// partition.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            var normalized = value ?? string.Empty;
            if (!SetProperty(ref _searchText, normalized))
                return;
            _core.LibrarySearchText = normalized;
            Refresh();
        }
    }

    /// <summary>Presented load/refresh error, if any.</summary>
    public ErrorViewModel? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    /// <summary>Whether an error is present.</summary>
    public bool HasError => Error is not null;

    /// <summary>Whether a library snapshot has loaded.</summary>
    public bool HasLoaded
    {
        get => _hasLoaded;
        private set => SetProperty(ref _hasLoaded, value);
    }

    /// <summary>Whether the initial library load is in flight.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Whether the initial library load is in flight before any snapshot loaded.</summary>
    public bool IsInitialLoading
    {
        get => _isInitialLoading;
        private set => SetProperty(ref _isInitialLoading, value);
    }

    /// <summary>Whether a loaded library is refreshing in place.</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    /// <summary>Whether the installed partition is empty, driving the Library empty state and
    /// Find games call to action.</summary>
    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    /// <summary>Whether installed games exist but the search matches none.</summary>
    public bool HasNoMatches
    {
        get => _hasNoMatches;
        private set => SetProperty(ref _hasNoMatches, value);
    }

    /// <summary>Whether any installed game row is visible.</summary>
    public bool HasInstalledGames
    {
        get => _hasInstalledGames;
        private set => SetProperty(ref _hasInstalledGames, value);
    }

    /// <summary>Snapshot stamp text.</summary>
    public string SnapshotStamp
    {
        get => _snapshotStamp;
        private set => SetProperty(ref _snapshotStamp, value);
    }

    /// <summary>Refresh command routed through Core's active-route refresh.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Navigates to Discover's top-level route.</summary>
    public RelayCommand FindGamesCommand { get; }

    /// <summary>Forces a fresh library load through the shell route refresh.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            await _refreshRoute().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    /// <summary>Copies current Core state into App properties. Always called on the UI thread.</summary>
    public void Refresh()
    {
        var all = _core.AllRows;
        var installed = _core.InstalledGames;
        if (!ReferenceEquals(_all, all) || !ReferenceEquals(_matches, installed))
        {
            var changed = !ReferenceEquals(_all, all);
            _all = all;
            _matches = installed;
            if (changed)
                RebuildCatalog();
            Project();
        }
        var offers = _core.LibraryDiscoverMatches;
        if (!ReferenceEquals(_offers, offers))
        {
            _offers = offers;
            DiscoverMatches = offers.Select(row => new LibraryRowViewModel(row, _openRow, _install)).ToArray();
        }
        Error = _errorFactory(_core.Error);
        HasLoaded = _core.HasLoaded;
        IsLoading = _core.IsLoading;
        IsInitialLoading = _core.IsLoading && !_core.HasLoaded;
        IsRefreshing = _core.IsRefreshing;
        IsEmpty = _core.IsInstalledEmpty;
        HasNoMatches = HasLoaded && !IsEmpty && !HasInstalledGames;
        SnapshotStamp = _core.Stamp is { } stamp
            ? $"{stamp.CatalogGeneration} r{stamp.Revision}"
            : string.Empty;
    }
}
