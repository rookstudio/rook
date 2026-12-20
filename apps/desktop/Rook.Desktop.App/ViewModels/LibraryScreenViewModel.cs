using System.Windows.Input;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Library;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One library/discover row projected for the UI thread. Actions only forward intent to
/// Core; installing still goes through the plan/consent dialog owned by
/// <c>ShellWindowViewModel</c>.</summary>
public sealed class LibraryRowViewModel
{
    /// <summary>Creates a row projection with its Open/Install commands.</summary>
    public LibraryRowViewModel(
        LibraryGameRow row,
        Func<LibraryGameRow, bool> openRow,
        Action<string> requestInstall)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(openRow);
        ArgumentNullException.ThrowIfNull(requestInstall);
        Key = row.Key;
        DisplayName = row.DisplayName;
        Summary = row.Summary ?? string.Empty;
        IsInstalled = row.IsInstalled;
        IsAvailable = row.IsAvailable;
        IsSuggested = row.Suggested;
        SuggestedText = row.Suggested && row.MatchedTriggers.Count > 0
            ? "Suggested: " + string.Join(", ", row.MatchedTriggers)
            : string.Empty;
        TagsText = row.Tags.Count == 0 ? string.Empty : "Tags: " + string.Join(", ", row.Tags);
        VersionText = row.IsInstalled
            ? row.InstalledVersion is { Length: > 0 } installed
                ? $"Installed {installed}"
                : "Installed"
            : row.OfferedVersion is { Length: > 0 } offered
                ? $"Version {offered}"
                : string.Empty;
        CanOpen = row.IsInstalled && !string.IsNullOrWhiteSpace(row.NavigationGameId);
        CanInstall = row.IsAvailable && row.Offer is not null;
        OpenCommand = new RelayCommand(() => _ = openRow(row));
        InstallCommand = new RelayCommand(() => requestInstall(row.Key));
    }

    /// <summary>Stable Core row key.</summary>
    public string Key { get; }

    /// <summary>Display name.</summary>
    public string DisplayName { get; }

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
public sealed class LibraryScreenViewModel : ObservableObject
{
    private readonly LibraryViewModel _core;
    private readonly Func<LibraryGameRow, bool> _openRow;
    private readonly Action _findGames;
    private readonly Func<Task> _refreshRoute;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private IReadOnlyList<LibraryRowViewModel> _installed = [];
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
        Action findGames,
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
        _findGames = findGames;
        _refreshRoute = refreshRoute;
        _requestRefresh = requestRefresh;
        _reportError = reportError;
        _errorFactory = errorFactory;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        FindGamesCommand = new RelayCommand(_findGames);
        Refresh();
    }

    /// <summary>Installed game rows after Library search filtering.</summary>
    public IReadOnlyList<LibraryRowViewModel> InstalledGames
    {
        get => _installed;
        private set
        {
            if (SetProperty(ref _installed, value))
                HasInstalledGames = value.Count > 0;
        }
    }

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
        var open = _openRow;
        Action<string> install = key => { _ = _core.RequestInstall(key); };
        InstalledGames = _core.InstalledGames
            .Select(row => new LibraryRowViewModel(row, open, install))
            .ToArray();
        DiscoverMatches = _core.LibraryDiscoverMatches
            .Select(row => new LibraryRowViewModel(row, open, install))
            .ToArray();
        Error = _errorFactory(_core.Error);
        HasLoaded = _core.HasLoaded;
        IsLoading = _core.IsLoading;
        IsInitialLoading = _core.IsLoading && !_core.HasLoaded;
        IsRefreshing = _core.IsRefreshing;
        IsEmpty = _core.IsInstalledEmpty;
        HasNoMatches = _core.HasNoInstalledMatches;
        SnapshotStamp = _core.Stamp is { } stamp
            ? $"{stamp.CatalogGeneration} r{stamp.Revision}"
            : string.Empty;
    }
}
