using System.Windows.Input;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Library;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One library row projected for the UI thread. Actions only forward intent to Core;
/// installing still goes through the plan/consent dialog owned by <c>ShellWindowViewModel</c>.</summary>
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

/// <summary>UI-thread adapter for the toolkit-neutral library/search surface. It projects rows,
/// forwards search and refresh to Core, and opens the shared plan/consent flow for available
/// offers through Core's install request seam.</summary>
public sealed class LibraryScreenViewModel : ObservableObject
{
    private readonly LibraryViewModel _core;
    private readonly Func<LibraryGameRow, bool> _openRow;
    private readonly Func<Task> _refreshRoute;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private IReadOnlyList<LibraryRowViewModel> _installed = [];
    private IReadOnlyList<LibraryRowViewModel> _available = [];
    private ErrorViewModel? _error;
    private string _searchText = string.Empty;
    private string _snapshotStamp = string.Empty;
    private string _registryText = string.Empty;
    private string _registryWarning = string.Empty;
    private string _activeTriggersText = string.Empty;
    private bool _hasLoaded;
    private bool _isLoading;
    private bool _isRefreshing;
    private bool _isEmpty;
    private bool _hasNoMatches;
    private bool _hasInstalledGames;
    private bool _hasAvailableGames;
    private bool _hasRegistryWarning;
    private bool _hasActiveTriggers;
    private bool _hasSuggestions;
    private int _suggestedCount;

    /// <summary>Creates the library adapter.</summary>
    public LibraryScreenViewModel(
        LibraryViewModel core,
        Func<LibraryGameRow, bool> openRow,
        Func<Task> refreshRoute,
        Action requestRefresh,
        Func<Exception, Task> reportError,
        Func<PresentedError?, ErrorViewModel?> errorFactory)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(openRow);
        ArgumentNullException.ThrowIfNull(refreshRoute);
        ArgumentNullException.ThrowIfNull(requestRefresh);
        ArgumentNullException.ThrowIfNull(reportError);
        ArgumentNullException.ThrowIfNull(errorFactory);
        _core = core;
        _openRow = openRow;
        _refreshRoute = refreshRoute;
        _requestRefresh = requestRefresh;
        _reportError = reportError;
        _errorFactory = errorFactory;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        Refresh();
    }

    /// <summary>Installed game rows after search filtering.</summary>
    public IReadOnlyList<LibraryRowViewModel> InstalledGames
    {
        get => _installed;
        private set => SetProperty(ref _installed, value);
    }

    /// <summary>Available signed registry game offers after search filtering.</summary>
    public IReadOnlyList<LibraryRowViewModel> AvailableGames
    {
        get => _available;
        private set => SetProperty(ref _available, value);
    }

    /// <summary>Search expression; writes immediately filter Core rows.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            var normalized = value ?? string.Empty;
            if (!SetProperty(ref _searchText, normalized))
                return;
            _core.SearchText = normalized;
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

    /// <summary>Whether a loaded library is refreshing in place.</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    /// <summary>Whether a loaded library is empty.</summary>
    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    /// <summary>Whether search matches nothing.</summary>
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

    /// <summary>Whether any available offer row is visible.</summary>
    public bool HasAvailableGames
    {
        get => _hasAvailableGames;
        private set => SetProperty(ref _hasAvailableGames, value);
    }

    /// <summary>Snapshot stamp text.</summary>
    public string SnapshotStamp
    {
        get => _snapshotStamp;
        private set => SetProperty(ref _snapshotStamp, value);
    }

    /// <summary>Registry source text.</summary>
    public string RegistryText
    {
        get => _registryText;
        private set => SetProperty(ref _registryText, value);
    }

    /// <summary>Registry warning text.</summary>
    public string RegistryWarning
    {
        get => _registryWarning;
        private set
        {
            if (SetProperty(ref _registryWarning, value))
                HasRegistryWarning = value.Length > 0;
        }
    }

    /// <summary>Whether a registry warning is present.</summary>
    public bool HasRegistryWarning
    {
        get => _hasRegistryWarning;
        private set => SetProperty(ref _hasRegistryWarning, value);
    }

    /// <summary>Detected host trigger summary.</summary>
    public string ActiveTriggersText
    {
        get => _activeTriggersText;
        private set => SetProperty(ref _activeTriggersText, value);
    }

    /// <summary>Whether any active host trigger is detected.</summary>
    public bool HasActiveTriggers
    {
        get => _hasActiveTriggers;
        private set => SetProperty(ref _hasActiveTriggers, value);
    }

    /// <summary>Whether any row is suggested by an active host trigger.</summary>
    public bool HasSuggestions
    {
        get => _hasSuggestions;
        private set => SetProperty(ref _hasSuggestions, value);
    }

    /// <summary>Number of suggested available offers.</summary>
    public int SuggestedCount
    {
        get => _suggestedCount;
        private set => SetProperty(ref _suggestedCount, value);
    }

    /// <summary>Refresh command routed through Core's active-route refresh.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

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
        AvailableGames = _core.AvailableGames
            .Select(row => new LibraryRowViewModel(row, open, install))
            .ToArray();
        Error = _errorFactory(_core.Error);
        HasLoaded = _core.HasLoaded;
        IsLoading = _core.IsLoading;
        IsRefreshing = _core.IsRefreshing;
        IsEmpty = _core.IsEmpty;
        HasNoMatches = _core.HasNoMatches;
        HasInstalledGames = InstalledGames.Count > 0;
        HasAvailableGames = AvailableGames.Count > 0;
        SnapshotStamp = _core.Stamp is { } stamp
            ? $"{stamp.CatalogGeneration} r{stamp.Revision}"
            : string.Empty;
        RegistryText = _core.RegistrySource is { Length: > 0 } source
            ? $"Registry: {source}"
            : string.Empty;
        RegistryWarning = _core.RegistryWarning ?? string.Empty;
        ActiveTriggersText = _core.ActiveTriggers.Count == 0
            ? string.Empty
            : "Detected: " + string.Join(", ", _core.ActiveTriggers);
        HasActiveTriggers = _core.ActiveTriggers.Count > 0;
        var suggested = AvailableGames.Count(row => row.IsSuggested);
        SuggestedCount = suggested;
        HasSuggestions = suggested > 0;
    }
}
