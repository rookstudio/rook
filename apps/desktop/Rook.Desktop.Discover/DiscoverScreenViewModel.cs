using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Library;

namespace Rook.Desktop.Discover;

/// <summary>One store provider and its install or library action.</summary>
public sealed record StoreEntry(string Name, string Label, RelayCommand Command);

/// <summary>UI-thread adapter for the Discover surface over Core's signed registry read model. It
/// projects available game offers, advisory trigger suggestions, registry metadata and errors. It
/// performs no mutation itself: installing forwards to Core's install request seam, which the
/// shell opens as a plan/consent dialog.</summary>
public sealed class DiscoverScreenViewModel : ObservableObject
{
    private readonly LibraryViewModel _core;
    private readonly Action<ModuleOffer> _install;
    private readonly Action _showLibrary;
    private readonly Func<string, string, string?, Task> _addLocal;
    private IReadOnlyList<ModuleOffer> _storeSource = [];
    private IReadOnlyList<StoreEntry> _stores = [];
    private string _localPath = string.Empty, _localName = string.Empty, _runner = string.Empty, _localError = string.Empty;
    private bool _editing;
    private readonly Func<LibraryGameRow, bool> _openRow;
    private readonly Func<Task> _refreshRoute;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private IReadOnlyList<LibraryRowViewModel> _suggested = [];
    private IReadOnlyList<LibraryRowViewModel> _available = [];
    private IReadOnlyList<LibraryRowViewModel> _otherAvailable = [];
    private ErrorViewModel? _error;
    private string _searchText = string.Empty;
    private string _snapshotStamp = string.Empty;
    private string _registryText = string.Empty;
    private string _registryWarning = string.Empty;
    private string _activeTriggersText = string.Empty;
    private bool _hasLoaded;
    private bool _isLoading;
    private bool _isInitialLoading;
    private bool _isRefreshing;
    private bool _isEmpty;
    private bool _hasNoMatches;
    private bool _hasSuggestedGames;
    private bool _hasOtherAvailableGames;
    private bool _hasRegistryWarning;
    private bool _hasActiveTriggers;
    private bool _hasSuggestions;
    private int _suggestedCount;

    /// <summary>Creates the discover adapter.</summary>
    public DiscoverScreenViewModel(
        LibraryViewModel core,
        Func<LibraryGameRow, bool> openRow,
        Func<Task> refreshRoute,
        Action requestRefresh,
        Func<Exception, Task> reportError,
        Func<PresentedError?, ErrorViewModel?> errorFactory,
        Action<ModuleOffer> install,
        Action showLibrary,
        Action<string> browseModules,
        Func<string, string, string?, Task> addLocal)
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
        _install = install;
        _showLibrary = showLibrary;
        _addLocal = addLocal;
        BrowseModulesCommand = new RelayCommand(() => browseModules(SearchText));
        AddLocalCommand = new AsyncRelayCommand(SaveLocalAsync);
        CancelLocalCommand = new RelayCommand(() => Editing = false);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        ClearSearchCommand = new RelayCommand(() => SearchText = string.Empty);
        Refresh();
    }

    /// <summary>Open the full module catalog with the current query.</summary>
    public RelayCommand BrowseModulesCommand { get; }
    /// <summary>Save the local launch entry without executing it.</summary>
    public AsyncRelayCommand AddLocalCommand { get; }
    /// <summary>Leave the draft without changing the library.</summary>
    public RelayCommand CancelLocalCommand { get; }
    /// <summary>Available store integrations.</summary>
    public IReadOnlyList<StoreEntry> Stores => _stores;
    /// <summary>Whether the executable editor is open.</summary>
    public bool Editing { get => _editing; private set => SetProperty(ref _editing, value); }
    /// <summary>Display name of the shortcut.</summary>
    public string LocalName { get => _localName; set => SetProperty(ref _localName, value); }
    /// <summary>Absolute path from the system file picker.</summary>
    public string LocalPath { get => _localPath; set => SetProperty(ref _localPath, value); }
    /// <summary>Optional compatibility runner.</summary>
    public string Runner { get => _runner; set => SetProperty(ref _runner, value); }
    /// <summary>Inline validation or persistence error.</summary>
    public string LocalError { get => _localError; private set => SetProperty(ref _localError, value); }

    internal void EditLocal(string path, string error = "")
    {
        LocalPath = path;
        LocalName = Path.GetFileNameWithoutExtension(path);
        Runner = string.Empty;
        LocalError = error;
        Editing = true;
    }

    private async Task SaveLocalAsync()
    {
        if (string.IsNullOrWhiteSpace(LocalName) || string.IsNullOrWhiteSpace(LocalPath))
        {
            LocalError = "Choose a file and give the game a name.";
            return;
        }
        LocalError = string.Empty;
        try
        {
            await _addLocal(LocalName.Trim(), LocalPath.Trim(), string.IsNullOrWhiteSpace(Runner) ? null : Runner.Trim());
            Editing = false;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LocalError = exception.Message;
        }
    }

    /// <summary>Restores the unfiltered catalog without downloading it again.</summary>
    public RelayCommand ClearSearchCommand { get; }

    /// <summary>Visible available offers marked by active host triggers, shown in the advisory
    /// Suggested section.</summary>
    public IReadOnlyList<LibraryRowViewModel> SuggestedGames
    {
        get => _suggested;
        private set
        {
            if (SetProperty(ref _suggested, value))
            {
                HasSuggestedGames = value.Count > 0;
                HasSuggestions = value.Count > 0;
                SuggestedCount = value.Count;
            }
        }
    }

    /// <summary>All available signed registry game offers after Discover search filtering.</summary>
    public IReadOnlyList<LibraryRowViewModel> AvailableGames
    {
        get => _available;
        private set => SetProperty(ref _available, value);
    }

    /// <summary>Visible available offers not marked by a host trigger, used for the main
    /// Available games section so suggested offers are not repeated there.</summary>
    public IReadOnlyList<LibraryRowViewModel> OtherAvailableGames
    {
        get => _otherAvailable;
        private set
        {
            if (SetProperty(ref _otherAvailable, value))
                HasOtherAvailableGames = value.Count > 0;
        }
    }

    /// <summary>Whether any suggested offer is visible.</summary>
    public bool HasSuggestedGames
    {
        get => _hasSuggestedGames;
        private set => SetProperty(ref _hasSuggestedGames, value);
    }

    /// <summary>Whether any non-suggested available offer is visible.</summary>
    public bool HasOtherAvailableGames
    {
        get => _hasOtherAvailableGames;
        private set => SetProperty(ref _hasOtherAvailableGames, value);
    }

    /// <summary>Search expression for available offers; writes filter Core's available
    /// partition.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            var normalized = value ?? string.Empty;
            if (!SetProperty(ref _searchText, normalized))
                return;
            _core.DiscoverSearchText = normalized;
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

    /// <summary>Whether the initial load is in flight.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Whether the initial load is in flight before any snapshot loaded.</summary>
    public bool IsInitialLoading
    {
        get => _isInitialLoading;
        private set => SetProperty(ref _isInitialLoading, value);
    }

    /// <summary>Whether a loaded snapshot is refreshing in place.</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    /// <summary>Whether no available signed registry game offers are present.</summary>
    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    /// <summary>Whether available offers exist but the Discover search matches none.</summary>
    public bool HasNoMatches
    {
        get => _hasNoMatches;
        private set => SetProperty(ref _hasNoMatches, value);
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

    /// <summary>Whether any visible offer is suggested by an active host trigger.</summary>
    public bool HasSuggestions
    {
        get => _hasSuggestions;
        private set => SetProperty(ref _hasSuggestions, value);
    }

    /// <summary>Number of visible suggested offers.</summary>
    public int SuggestedCount
    {
        get => _suggestedCount;
        private set => SetProperty(ref _suggestedCount, value);
    }

    /// <summary>Refresh command routed through Core's active-route refresh.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Forces a fresh discover load through the shell route refresh.</summary>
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

    private IReadOnlyList<LibraryGameRow> _visibleOffers = [];

    /// <summary>Copies current Core state into App properties. Always called on the UI thread.</summary>
    public void Refresh()
    {
        var stores = _core.Stores;
        if (!ReferenceEquals(stores, _storeSource))
        {
            _storeSource = stores;
            _stores = stores.Select(offer => new StoreEntry(offer.DisplayName,
                offer.Installed ? "Open library" : "Connect",
                new RelayCommand(offer.Installed ? _showLibrary : () => _install(offer)))).ToArray();
            OnPropertyChanged(nameof(Stores));
        }
        var offers = _core.AvailableGames;
        if (!ReferenceEquals(_visibleOffers, offers))
        {
            _visibleOffers = offers;
            Action<string> install = key => _ = _core.RequestInstall(key);
            AvailableGames = offers.Select(row => new LibraryRowViewModel(row, _openRow, install)).ToArray();
            SuggestedGames = AvailableGames.Where(row => row.IsSuggested).ToArray();
            OtherAvailableGames = AvailableGames.Where(row => !row.IsSuggested).ToArray();
        }
        Error = _errorFactory(_core.Error ?? _core.RegistryError);
        HasLoaded = _core.HasLoaded;
        IsLoading = _core.IsLoading;
        IsInitialLoading = _core.IsLoading && !_core.HasLoaded;
        IsRefreshing = _core.IsRefreshing;
        IsEmpty = !HasError && _core.IsAvailableEmpty;
        HasNoMatches = !HasError && _core.HasNoAvailableMatches;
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
    }
}
