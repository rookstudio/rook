using System.ComponentModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Platform;
using Rook.Desktop.App.Theme;
using Rook.Desktop.App.Threading;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.ViewModels;

/// <summary>Root UI-thread adapter over the toolkit-neutral shell. Every Core notification is
/// marshaled through <see cref="UiThreadGate"/>; views bind only to App projection properties and
/// commands, never to Core view models or background-raised Core events. The adapter forwards
/// user intent to Core and keeps all consent, plan and prompt validation in Core.</summary>
public sealed class ShellWindowViewModel : ObservableObject, IDisposable, ILibraryNavigation, IDiscoverNavigation
{
    private readonly ShellViewModel _shell;
    private readonly IDesktopPreferencesStore _preferencesStore;
    private readonly ThemeService _theme;
    private readonly UiThreadGate _gate;
    private readonly ExternalLinkService _links;
    private readonly object _saveLock = new();
    private ShellRoute _observedRoute = new LibraryRoute();
    private string? _gameParentSurfaceId;
    private readonly Dictionary<string, OperationSession> _observedSessions = new(StringComparer.Ordinal);
    private Task _saveTail = Task.CompletedTask;
    private DesktopPreferences _preferences;
    private int _refreshQueued;
    private int _refreshing;
    private volatile bool _disposed;
    private ConsentDialogViewModel? _consentDialog;
    private PromptDialogViewModel? _promptDialog;
    private ErrorViewModel? _errorBanner;
    private ErrorViewModel? _connectionError;
    private DaemonConnectionState _connectionState;
    private string _connectionText = string.Empty;
    private string _connectionTone = "neutral";
    private string _connectionObservedAt = string.Empty;
    private string _connectionEndpoint = string.Empty;
    private string _connectionDaemonVersion = string.Empty;
    private bool _showConnectionActions;
    private bool _isDaemonUnavailable;
    private bool _canStartDaemon;
    private bool _canRestartDaemon;
    private bool _canRetryConnection;
    private int _connectionTransitionSequence;
    private bool _canGoBack;
    private bool _canGoForward;
    private bool _isOverviewActive;
    private bool _isGameActive;
    private bool _isLibraryActive;
    private bool _isDiscoverActive;
    private bool _isSurfaceActive;
    private bool _isPlayActive;
    private bool _isPlayMode;
    private bool _isLibraryRouteActive;
    private string _presentationMode = ShellPresentationModes.Desktop;
    private bool _showLibraryManagement;
    private ModuleSurface? _lastCatalogSurface;
    private ModuleSurface? _projectedSurface;
    private ModuleSurface? _catalogProjected;
    private bool _isModulesActive;
    private bool _isOperationsActive;
    private bool _isSettingsActive;
    private bool _isDiagnosticsActive;
    private string _routeToken = string.Empty;
    private string _routeTitle = string.Empty;
    private bool _hasErrorBanner;
    private bool _hasConsentDialog;
    private bool _hasPromptDialog;
    private bool _isOperationDockOpen = true;
    private string _selectedTheme = "system";
    private int _windowWidth = 1280;
    private int _windowHeight = 800;
    private string _windowStateToken = "normal";
    private string _stateWatchText = string.Empty;
    private bool _resyncPending;
    private string _stateErrorText = string.Empty;
    private readonly IReadOnlyList<IDesktopSurface> _desktopSurfaces;
    private Control? _nativeSurfaceView;
    private IDesktopSurface? _nativeSurfaceFactory;
    private ModuleSurface? _nativeSurfaceSnapshot;

    /// <summary>Creates the root adapter and starts observing Core notifications through the gate.</summary>
    public ShellWindowViewModel(
        ShellViewModel shell,
        IDesktopPreferencesStore preferencesStore,
        DesktopPreferences initialPreferences,
        ThemeService theme,
        UiThreadGate gate,
        ExternalLinkService externalLinks,
        IReadOnlyList<IDesktopSurface>? desktopSurfaces = null)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(preferencesStore);
        ArgumentNullException.ThrowIfNull(initialPreferences);
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(externalLinks);
        _shell = shell;
        _preferencesStore = preferencesStore;
        _preferences = initialPreferences;
        _theme = theme;
        _gate = gate;
        _links = externalLinks;
        _desktopSurfaces = desktopSurfaces?.ToArray() ?? [];
        DesktopViews = new DesktopViewSession(shell, _desktopSurfaces, id => Navigate(new SurfaceRoute(id)));
        _selectedTheme = ThemeService.Normalize(initialPreferences.ThemeId);
        _windowWidth = initialPreferences.WindowWidth;
        _windowHeight = initialPreferences.WindowHeight;
        _windowStateToken = initialPreferences.WindowState;
        _isOperationDockOpen = initialPreferences.OperationDockOpen;
        _presentationMode = string.Equals(initialPreferences.LastRoute, "play", StringComparison.Ordinal)
            ? ShellPresentationModes.Play
            : ShellPresentationModes.Normalize(initialPreferences.PresentationMode);
        _isPlayMode = _presentationMode == ShellPresentationModes.Play;
        _connectionState = shell.Session.State;

        Overview = new OverviewScreenViewModel(
            shell.Overview,
            OpenGame,
            ScheduleRefresh,
            ReportErrorAsync,
            CreateError);
        Workspace = new GameWorkspaceScreenViewModel(
            shell.GameWorkspace,
            LaunchSelectedGameAsync,
            ScheduleRefresh,
            ReportErrorAsync,
            CreateError);
        Operations = new OperationsScreenViewModel(
            shell.OperationsList,
            ScheduleRefresh,
            ReportErrorAsync,
            CreateError);
        Modules = new ModulesScreenViewModel(
            shell.Modules,
            ScheduleRefresh,
            ReportErrorAsync,
            CreateError,
            moduleId => _shell.Modules.RequestUnsandboxedGrant(moduleId),
            moduleId => _shell.Modules.RequestUnsandboxedRevoke(moduleId));
        Library = new LibraryScreenViewModel(
            shell.Library,
            OpenLibraryRow,
            FindGames,
            OpenLibraryManagement,
            initialPreferences.Library,
            library => _ = EnqueuePreferenceUpdateAsync(current => current with { Library = library }),
            () => _shell.RefreshCurrentRouteAsync(),
            ScheduleRefresh,
            ReportErrorAsync,
            CreateError);
        Discover = new DiscoverScreenViewModel(
            shell.Library,
            OpenLibraryRow,
            () => _shell.RefreshCurrentRouteAsync(),
            ScheduleRefresh,
            ReportErrorAsync,
            CreateError);
        Presentation = new Rook.Desktop.Play.PlayModule(
            new LibraryPresentationContext(Library, shell.GameActions.LaunchTargets, ShowLaunchPlan));
        Surface = new SurfaceScreenViewModel(OpenGame, RefreshCurrentRouteAsync);
        CatalogSections = new SurfaceScreenViewModel(OpenGame, RefreshCurrentRouteAsync);
        Library.PropertyChanged += OnLibraryPropertyChanged;
        Settings = new SettingsScreenViewModel(
            shell.Settings,
            ScheduleRefresh,
            ReportErrorAsync,
            CreateError);
        Doctor = new DoctorScreenViewModel(
            shell.Doctor,
            ScheduleRefresh,
            ReportErrorAsync,
            CreateError);
        OperationDock = new OperationDockViewModel(
            shell.Operations,
            externalLinks,
            ReportErrorAsync,
            ScheduleRefresh)
        {
            IsOpen = _isOperationDockOpen,
        };
        _promptDialog = new PromptDialogViewModel(AnswerPromptAsync, CreateError);

        NavigateOverviewCommand = new RelayCommand(() => Navigate(new OverviewRoute()));
        NavigatePlayCommand = new RelayCommand(OpenPlayShelf);
        ReturnToShelfCommand = new RelayCommand(ReturnToShelf);
        NavigateLibraryCommand = new RelayCommand(OpenLibraryManagement);
        NavigateDiscoverCommand = new RelayCommand(() => Navigate(new DiscoverRoute()));
        NavigateOperationsCommand = new RelayCommand(() => Navigate(new OperationsRoute()));
        NavigateModulesCommand = new RelayCommand(() => Navigate(new ModulesRoute()));
        NavigateSettingsCommand = new RelayCommand(() => Navigate(new SettingsRoute()));
        NavigateDiagnosticsCommand = new RelayCommand(() => Navigate(new DiagnosticsRoute()));
        ToggleCatalogModeCommand = new RelayCommand(ToggleCatalogMode);
        TogglePresentationModeCommand = new RelayCommand(() => _ = TogglePresentationModeAsync());
        BackCommand = new RelayCommand(() => NavigateAction(_shell.Back), () => CanGoBack);
        ForwardCommand = new RelayCommand(() => NavigateAction(_shell.Forward), () => CanGoForward);
        DismissErrorCommand = new RelayCommand(DismissError);
        StartDaemonCommand = new AsyncRelayCommand(StartDaemonAsync, () => CanStartDaemon);
        RestartDaemonCommand = new AsyncRelayCommand(RestartDaemonAsync, () => CanRestartDaemon);
        RetryConnectionCommand = new AsyncRelayCommand(RetryConnectionAsync, () => CanRetryConnection);
        ToggleOperationDockCommand = new RelayCommand(() =>
        {
            if (OperationDock.HasOperations)
                _ = SetOperationDockOpenAsync(!IsOperationDockOpen);
            else
                Navigate(new OperationsRoute());
        });

        shell.PropertyChanged += OnShellPropertyChanged;
        shell.Overview.Changed += OnCoreChanged;
        shell.GameWorkspace.Changed += OnCoreChanged;
        shell.Library.Changed += OnCoreChanged;
        shell.Library.InstallRequested += OnLibraryInstallRequested;
        shell.Modules.Changed += OnCoreChanged;
        shell.Modules.UnsandboxedRequested += OnModuleUnsandboxedRequested;
        shell.OperationsList.Changed += OnCoreChanged;
        shell.Settings.Changed += OnCoreChanged;
        shell.Doctor.Changed += OnCoreChanged;
        shell.Doctor.Diagnostics.Changed += OnCoreChanged;
        shell.Navigation.Changed += OnCoreChanged;
        shell.Session.Changed += OnCoreChanged;
        shell.Session.StateChanged += OnSessionStateChanged;
        shell.PromptQueue.Changed += OnCoreChanged;
        shell.Operations.SessionChanged += OnBoardSessionChanged;
        shell.Operations.PromptAvailable += OnBoardPromptAvailable;
        shell.Operations.PromptResolved += OnBoardPromptResolved;
        shell.Operations.Terminal += OnBoardTerminal;
        shell.Operations.Faulted += OnBoardFaulted;
        if (shell.State is { } state)
        {
            state.StatusChanged += OnStateStatusChanged;
            state.Faulted += OnStateFaulted;
            state.ResyncAcknowledged += OnResyncAcknowledged;
            state.ResyncAcknowledgementFailed += OnResyncAcknowledgementFailed;
            state.WatchError += OnStateFaulted;
        }
        RefreshNow();
    }

    /// <summary>The underlying Core shell, exposed to tests for deterministic task waits.</summary>
    public ShellViewModel Shell => _shell;

    /// <summary>Threading gate used for all Core-to-UI transitions.</summary>
    public UiThreadGate Gate => _gate;

    /// <summary>Overview screen adapter.</summary>
    public OverviewScreenViewModel Overview { get; }

    /// <summary>Game workspace screen adapter.</summary>
    public GameWorkspaceScreenViewModel Workspace { get; }

    /// <summary>Installed-only library screen adapter.</summary>
    public LibraryScreenViewModel Library { get; }

    internal IDesktopPresentation Presentation { get; }
    private bool _gameFromPlay;

    /// <summary>Parent shelf of the game workspace, independent of history within the workspace.</summary>
    public string ParentShelf => _gameFromPlay
        ? "Play"
        : _gameParentSurfaceId is { } surfaceId
            && SurfaceRouting.FindScreen(_shell.Library.Surfaces, surfaceId) is { } surface
                ? SurfaceNavItem.DisplayTitle(surface)
                : Library.Title;

    /// <summary>Whether the Play shelf presentation is visible for the Library route.</summary>
    public bool IsPlayActive
    {
        get => _isPlayActive;
        private set => SetProperty(ref _isPlayActive, value);
    }

    /// <summary>Persisted independent shell presentation mode token (<c>desktop</c> or <c>play</c>).</summary>
    public string PresentationMode => _presentationMode;

    /// <summary>Whether the shell presentation mode is Play. The mode persists across routes and
    /// management/other screens without creating navigation history.</summary>
    public bool IsPlayMode
    {
        get => _isPlayMode;
        private set
        {
            if (SetProperty(ref _isPlayMode, value))
                OnPropertyChanged(nameof(IsDesktopMode));
        }
    }

    /// <summary>Whether normal desktop presentation is selected.</summary>
    public bool IsDesktopMode => !_isPlayMode;

    /// <summary>Whether the current semantic route is the single real Library route.</summary>
    public bool IsLibraryRouteActive
    {
        get => _isLibraryRouteActive;
        private set => SetProperty(ref _isLibraryRouteActive, value);
    }

    /// <summary>Whether a module-supplied surface screen owns the content area.</summary>
    public bool IsSurfaceActive
    {
        get => _isSurfaceActive;
        private set => SetProperty(ref _isSurfaceActive, value);
    }

    /// <summary>Ordinary version 1 module surfaces exposed as dynamic navigation screens.</summary>
    public IReadOnlyList<SurfaceNavItem> SurfaceScreens { get; private set; } = [];

    /// <summary>Review and enable a signed companion for this process only.</summary>
    public DesktopViewSession DesktopViews { get; }

    /// <summary>Active ordinary surface screen projection.</summary>
    public SurfaceScreenViewModel Surface { get; }

    /// <summary>Native presentation for the active routed surface snapshot, when a trusted
    /// companion claims it and can render this snapshot; otherwise null for the data fallback.</summary>
    public Control? NativeSurfaceView
    {
        get => _nativeSurfaceView;
        private set
        {
            if (ReferenceEquals(_nativeSurfaceView, value))
                return;
            _nativeSurfaceView = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNativeSurface));
        }
    }

    /// <summary>Whether a native surface view owns the routed surface content.</summary>
    public bool HasNativeSurface => _nativeSurfaceView is not null;

    /// <summary>Sections supplied alongside the catalog surface, rendered in Library.</summary>
    public SurfaceScreenViewModel CatalogSections { get; }

    /// <summary>The authoritative module-supplied catalog surface, when present.</summary>
    public ModuleSurface? CatalogSurface => SurfaceRouting.Catalog(_shell.Library.Surfaces);

    /// <summary>Whether the shell has a module-supplied catalog mapped to Library/Play.</summary>
    public bool HasCatalogSurface => CatalogSurface is not null;

    /// <summary>Whether the Library/Play presentation switch is available on the Library route.
    /// Legacy Library routes stay usable without a catalog surface and keep the existing rail.</summary>
    public bool IsCatalogModeAvailable =>
        !IsDaemonUnavailable && HasCatalogSurface && IsLibraryRouteActive;

    /// <summary>Label for switching between Library management and Play presentation.</summary>
    public string CatalogModeLabel => IsPlayActive ? "Manage library" : "Presentation";

    /// <summary>Discover screen adapter over signed registry offers and advisory suggestions.</summary>
    public DiscoverScreenViewModel Discover { get; }

    /// <summary>Operations screen adapter.</summary>
    public OperationsScreenViewModel Operations { get; }

    /// <summary>Read-only modules screen adapter.</summary>
    public ModulesScreenViewModel Modules { get; }

    /// <summary>Read-only settings screen adapter.</summary>
    public SettingsScreenViewModel Settings { get; }

    /// <summary>Read-only doctor screen adapter.</summary>
    public DoctorScreenViewModel Doctor { get; }

    /// <summary>Shell-level operation dock adapter.</summary>
    public OperationDockViewModel OperationDock { get; }

    /// <summary>Shell-level prompt dialog adapter.</summary>
    public PromptDialogViewModel PromptDialog => _promptDialog
        ?? throw new ObjectDisposedException(nameof(ShellWindowViewModel));

    /// <summary>Active consent dialog, or null.</summary>
    public ConsentDialogViewModel? ConsentDialog
    {
        get => _consentDialog;
        private set
        {
            if (SetProperty(ref _consentDialog, value))
            {
                HasConsentDialog = value is not null;
                OnPropertyChanged(nameof(HasConsentDialog));
            }
        }
    }

    /// <summary>Whether a consent dialog is open.</summary>
    public bool HasConsentDialog
    {
        get => _hasConsentDialog;
        private set => SetProperty(ref _hasConsentDialog, value);
    }

    /// <summary>Whether a prompt dialog is open.</summary>
    public bool HasPromptDialog
    {
        get => _hasPromptDialog;
        private set => SetProperty(ref _hasPromptDialog, value);
    }

    /// <summary>Current error banner projection.</summary>
    public ErrorViewModel? ErrorBanner
    {
        get => _errorBanner;
        private set
        {
            if (SetProperty(ref _errorBanner, value))
                HasErrorBanner = value is not null;
        }
    }

    /// <summary>Whether an error banner is visible.</summary>
    public bool HasErrorBanner
    {
        get => _hasErrorBanner;
        private set => SetProperty(ref _hasErrorBanner, value);
    }

    /// <summary>Current connection state.</summary>
    public DaemonConnectionState ConnectionState
    {
        get => _connectionState;
        private set
        {
            if (!SetProperty(ref _connectionState, value)) return;
            OnPropertyChanged(nameof(Online));
            OnPropertyChanged(nameof(Presence));
        }
    }

    /// <summary>Only a ready daemon is online.</summary>
    public bool Online => ConnectionState == DaemonConnectionState.Ready;
    /// <summary>Compact daemon status for the sidebar.</summary>
    public string Presence => Online ? "Online" : ConnectionState == DaemonConnectionState.Connecting ? "Connecting…" : "Offline";

    private string _profileName = Environment.UserName;
    /// <summary>Selected account, or the local desktop user without a selected account.</summary>
    public string ProfileName => _profileName;
    /// <summary>Initials for the local avatar.</summary>
    public string Initials
    {
        get
        {
            var parts = ProfileName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return string.Empty;
            var first = System.Globalization.StringInfo.GetNextTextElement(parts[0]);
            var second = parts.Length > 1 ? System.Globalization.StringInfo.GetNextTextElement(parts[^1])
                : System.Globalization.StringInfo.GetNextTextElement(parts[0], first.Length);
            return (first + second).ToUpperInvariant();
        }
    }

    /// <summary>Connection status text.</summary>
    public string ConnectionText
    {
        get => _connectionText;
        private set => SetProperty(ref _connectionText, value);
    }

    /// <summary>Connection status tone token.</summary>
    public string ConnectionTone
    {
        get => _connectionTone;
        private set => SetProperty(ref _connectionTone, value);
    }

    /// <summary>Connection error projection.</summary>
    public ErrorViewModel? ConnectionError
    {
        get => _connectionError;
        private set
        {
            if (SetProperty(ref _connectionError, value))
                OnPropertyChanged(nameof(HasConnectionError));
        }
    }

    /// <summary>Whether a connection error is present.</summary>
    public bool HasConnectionError => ConnectionError is not null;

    /// <summary>Last connection observation timestamp.</summary>
    public string ConnectionObservedAt
    {
        get => _connectionObservedAt;
        private set => SetProperty(ref _connectionObservedAt, value);
    }

    /// <summary>Active daemon endpoint path.</summary>
    public string ConnectionEndpoint
    {
        get => _connectionEndpoint;
        private set => SetProperty(ref _connectionEndpoint, value);
    }

    /// <summary>Daemon version from the status snapshot when available.</summary>
    public string ConnectionDaemonVersion
    {
        get => _connectionDaemonVersion;
        private set => SetProperty(ref _connectionDaemonVersion, value);
    }

    /// <summary>Whether Start/Retry connection actions are visible.</summary>
    public bool ShowConnectionActions
    {
        get => _showConnectionActions;
        private set => SetProperty(ref _showConnectionActions, value);
    }

    /// <summary>Whether the current connection state should present the clean unavailable content
    /// placeholder instead of route content.</summary>
    public bool IsDaemonUnavailable
    {
        get => _isDaemonUnavailable;
        private set => SetProperty(ref _isDaemonUnavailable, value);
    }

    /// <summary>Whether explicit Start can be requested now.</summary>
    public bool CanStartDaemon
    {
        get => _canStartDaemon;
        private set
        {
            if (SetProperty(ref _canStartDaemon, value))
                StartDaemonCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether explicit Restart is available for a restart-required endpoint.</summary>
    public bool CanRestartDaemon
    {
        get => _canRestartDaemon;
        private set
        {
            if (SetProperty(ref _canRestartDaemon, value))
                RestartDaemonCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether explicit Retry can be requested now.</summary>
    public bool CanRetryConnection
    {
        get => _canRetryConnection;
        private set
        {
            if (SetProperty(ref _canRetryConnection, value))
                RetryConnectionCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether back navigation is available.</summary>
    public bool CanGoBack
    {
        get => _canGoBack;
        private set
        {
            if (SetProperty(ref _canGoBack, value))
                BackCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether forward navigation is available.</summary>
    public bool CanGoForward
    {
        get => _canGoForward;
        private set
        {
            if (SetProperty(ref _canGoForward, value))
                ForwardCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether the overview route is active.</summary>
    public bool IsOverviewActive
    {
        get => _isOverviewActive;
        private set => SetProperty(ref _isOverviewActive, value);
    }

    /// <summary>Whether a game workspace route is active.</summary>
    public bool IsGameActive
    {
        get => _isGameActive;
        private set => SetProperty(ref _isGameActive, value);
    }

    /// <summary>Whether the library owns the current route.</summary>
    public bool InLibrary => IsLibraryActive || IsDiscoverActive || IsGameActive;

    /// <summary>Game workspaces select their own pin rather than the library.</summary>
    public bool LibraryRootSelected => IsDiscoverActive || IsLibraryActive && Library.AllSelected;

    private void RefreshSidebar()
    {
        var name = Overview.Accounts.FirstOrDefault(a => a.Selected || a.Id == Overview.SelectedAccountId)?.Username;
        if (SetProperty(ref _profileName, string.IsNullOrWhiteSpace(name) ? Environment.UserName : name, nameof(ProfileName)))
            OnPropertyChanged(nameof(Initials));

        var gameId = _shell.CurrentRoute switch
        {
            GameRoute game => game.GameId,
            GameContentRoute content => content.GameId,
            _ => null,
        };
        foreach (var pin in Library.Pins)
            pin.IsCurrent = gameId != null && pin.NavigationId == gameId;
    }

    /// <summary>Whether the breadcrumb opens the collection picker.</summary>
    public bool CollectionPath => IsLibraryActive && Library.InCollection;

    private static string SectionName(ShellRoute route) => route switch
    {
        SurfaceRoute => "Surface",
        LibraryRoute or GameRoute or GameContentRoute => "Library",
        DiscoverRoute => "Discover",
        ModulesRoute => "Modules",
        OperationsRoute => "Operations",
        SettingsRoute => "Settings",
        DiagnosticsRoute => "Doctor",
        _ => "Overview",
    };

    private (string Surface, string Section, string? Item)? _surfaceTarget;

    internal void OpenSection(string surfaceId, string sectionId, string? itemId = null)
    {
        _surfaceTarget = (surfaceId, sectionId, itemId);
        Navigate(new SurfaceRoute(surfaceId));
    }

    private void RefreshSurfaceProjection(ShellRoute route)
    {
        var surfaces = _shell.Library.Surfaces;
        var screens = SurfaceRouting.Screens(surfaces);
        var currentSurfaceId = route is SurfaceRoute surfaceRoute ? surfaceRoute.SurfaceId : null;
        var changed = screens.Count != SurfaceScreens.Count;
        if (!changed)
        {
            for (var index = 0; index < screens.Count; index++)
            {
                if (SurfaceScreens[index].Matches(screens[index])
                    && ReferenceEquals(SurfaceScreens[index].Companion, Companion(screens[index].Id)))
                {
                    continue;
                }
                changed = true;
                break;
            }
        }
        if (changed)
        {
            SurfaceScreens = screens
                .Select(screen => new SurfaceNavItem(screen, id => Navigate(new SurfaceRoute(id)))
                {
                    Companion = Companion(screen.Id),
                })
                .ToArray();
            OnPropertyChanged(nameof(SurfaceScreens));
        }
        foreach (var entry in SurfaceScreens)
        {
            entry.IsCurrent = currentSurfaceId is not null
                && string.Equals(entry.Id, currentSurfaceId, StringComparison.Ordinal);
        }

        var catalog = SurfaceRouting.Catalog(surfaces);
        if (!ReferenceEquals(_lastCatalogSurface, catalog))
        {
            _lastCatalogSurface = catalog;
            OnPropertyChanged(nameof(CatalogSurface));
            OnPropertyChanged(nameof(HasCatalogSurface));
        }
        if (route is SurfaceRoute activeRoute)
        {
            var active = SurfaceRouting.FindScreen(surfaces, activeRoute.SurfaceId);
            if (active is not null)
            {
                if (!ReferenceEquals(_projectedSurface, active)
                    || !Surface.IsActive
                    || !string.Equals(Surface.SurfaceId, active.Id, StringComparison.Ordinal))
                {
                    Surface.Project(active, active: true);
                    _projectedSurface = active;
                }
                if (_surfaceTarget is { } target && active.Id == target.Surface)
                {
                    _surfaceTarget = null;
                    Surface.Select(Surface.Items.FirstOrDefault(item => item.SectionId == target.Section
                        && (target.Item is null || item.Id == target.Item)));
                }
                SyncNativeSurface(active);
            }
            else if (_shell.Library.HasLoaded)
            {
                Surface.ShowUnavailable(activeRoute.SurfaceId);
                _projectedSurface = null;
                DetachNativeSurface();
            }
            else
            {
                Surface.ShowLoading(activeRoute.SurfaceId);
                _projectedSurface = null;
                DetachNativeSurface();
            }
        }
        else
        {
            _surfaceTarget = null;
            Surface.Deactivate();
            PruneInactiveNativeSurface(surfaces);
        }

        if (catalog is not null && IsLibraryActive)
        {
            if (!ReferenceEquals(_catalogProjected, catalog)
                || !CatalogSections.IsActive
                || !string.Equals(CatalogSections.SurfaceId, catalog.Id, StringComparison.Ordinal))
            {
                CatalogSections.Project(catalog, active: true);
                _catalogProjected = catalog;
            }
        }
        else
        {
            CatalogSections.Deactivate();
        }
        OnPropertyChanged(nameof(IsCatalogModeAvailable));
        OnPropertyChanged(nameof(CatalogModeLabel));
    }

    private void SyncNativeSurface(ModuleSurface surface)
    {
        var factory = FindDesktopSurface(surface);
        if (factory is null)
        {
            DetachNativeSurface();
            return;
        }
        if (ReferenceEquals(_nativeSurfaceFactory, factory)
            && ReferenceEquals(_nativeSurfaceSnapshot, surface))
        {
            return;
        }
        DetachNativeSurface();
        try
        {
            var view = factory.CreateView(new DesktopSurfaceContext(
                surface,
                itemId => RequestSurfaceInstall(surface.Id, itemId),
                () => _ = RefreshCurrentRouteAsync(),
                () =>
                {
                    if (_shell.Navigation.CanGoBack)
                        NavigateAction(_shell.Back);
                },
                _shell.Navigation.CanGoBack)
            {
                RequestRemove = itemId => RequestSurfaceRemove(surface.Id, itemId),
            });
            _nativeSurfaceFactory = factory;
            _nativeSurfaceSnapshot = surface;
            if (view is not null)
                NativeSurfaceView = view;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _nativeSurfaceFactory = factory;
            _nativeSurfaceSnapshot = surface;
            _shell.ShowError(exception);
        }
    }

    internal void ReportPlacementFailure(Exception error) => _shell.ShowError(error);

    private IDesktopSurface? Companion(string id)
    {
        foreach (var factory in _desktopSurfaces)
            if (factory.SurfaceId == id) return factory;
        return DesktopViews.Resolve(id);
    }

    private IDesktopSurface? FindDesktopSurface(ModuleSurface surface)
    {
        try
        {
            var factory = Companion(surface.Id);
            return factory?.CanRender(surface) == true ? factory : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _shell.ShowError(exception);
            return null;
        }
    }

    private void PruneInactiveNativeSurface(IReadOnlyList<ModuleSurface> surfaces)
    {
        if (_nativeSurfaceSnapshot is null)
            return;
        foreach (var surface in surfaces)
        {
            if (ReferenceEquals(surface, _nativeSurfaceSnapshot))
                return;
        }
        DetachNativeSurface();
    }

    private void DetachNativeSurface(bool notify = true)
    {
        var view = _nativeSurfaceView;
        _nativeSurfaceFactory = null;
        _nativeSurfaceSnapshot = null;
        if (view is null)
            return;
        if (notify)
            NativeSurfaceView = null;
        else
            _nativeSurfaceView = null;
        if (view is IDisposable disposable)
        {
            try { disposable.Dispose(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (!_disposed) _shell.ShowError(error);
            }
        }
    }

    private void ApplyPresentationMode(string mode, bool persist = true)
    {
        var normalized = ShellPresentationModes.Normalize(mode);
        var changed = !string.Equals(_presentationMode, normalized, StringComparison.Ordinal);
        _presentationMode = normalized;
        _showLibraryManagement = false;
        if (changed)
        {
            OnPropertyChanged(nameof(PresentationMode));
            IsPlayMode = normalized == ShellPresentationModes.Play;
            if (persist)
            {
                _ = EnqueuePreferenceUpdateAsync(current =>
                    string.Equals(current.PresentationMode, normalized, StringComparison.Ordinal)
                        ? current
                        : current with { PresentationMode = normalized });
            }
        }
    }

    private void OpenPlayShelf()
    {
        ApplyPresentationMode(ShellPresentationModes.Play);
        _showLibraryManagement = false;
        if (_shell.CurrentRoute is not LibraryRoute)
            Navigate(new LibraryRoute());
        else
            ScheduleRefresh();
    }

    private void OpenLibraryManagement()
    {
        _showLibraryManagement = true;
        if (_shell.CurrentRoute is not LibraryRoute)
            Navigate(new LibraryRoute());
        else
            ScheduleRefresh();
    }

    private void ToggleCatalogMode()
    {
        if (IsPlayActive)
        {
            _showLibraryManagement = true;
            ScheduleRefresh();
            return;
        }
        _showLibraryManagement = false;
        if (!IsPlayMode)
            ApplyPresentationMode(ShellPresentationModes.Play);
        ScheduleRefresh();
    }

    private void ReturnToShelf()
    {
        if (_gameFromPlay)
        {
            OpenPlayShelf();
            return;
        }
        if (_gameParentSurfaceId is { } surfaceId
            && SurfaceRouting.FindScreen(_shell.Library.Surfaces, surfaceId) is not null)
        {
            Navigate(new SurfaceRoute(surfaceId));
            return;
        }
        OpenLibraryManagement();
    }

    private void OnLibraryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (IsPlayActive && e.PropertyName is nameof(Library.InstalledGames) or nameof(Library.FavoriteCount) or nameof(Library.Collections))
            Presentation.Refresh();
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(Library.AllSelected))
            OnPropertyChanged(nameof(LibraryRootSelected));
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(Library.InCollection))
            OnPropertyChanged(nameof(CollectionPath));
    }

    /// <summary>Whether the library/search route is active.</summary>
    public bool IsLibraryActive
    {
        get => _isLibraryActive;
        private set => SetProperty(ref _isLibraryActive, value);
    }

    /// <summary>Whether the discover route is active.</summary>
    public bool IsDiscoverActive
    {
        get => _isDiscoverActive;
        private set => SetProperty(ref _isDiscoverActive, value);
    }

    /// <summary>Whether the modules route is active.</summary>
    public bool IsModulesActive
    {
        get => _isModulesActive;
        private set => SetProperty(ref _isModulesActive, value);
    }

    /// <summary>Whether the operations route is active.</summary>
    public bool IsOperationsActive
    {
        get => _isOperationsActive;
        private set => SetProperty(ref _isOperationsActive, value);
    }

    /// <summary>Whether the settings route is active.</summary>
    public bool IsSettingsActive
    {
        get => _isSettingsActive;
        private set => SetProperty(ref _isSettingsActive, value);
    }

    /// <summary>Whether the doctor/diagnostics route is active.</summary>
    public bool IsDiagnosticsActive
    {
        get => _isDiagnosticsActive;
        private set => SetProperty(ref _isDiagnosticsActive, value);
    }

    /// <summary>Current route token for display.</summary>
    public string RouteToken
    {
        get => _routeToken;
        private set => SetProperty(ref _routeToken, value);
    }

    /// <summary>Human-readable location; route tokens remain for connection diagnostics.</summary>
    public string RouteTitle
    {
        get => _routeTitle;
        private set => SetProperty(ref _routeTitle, value);
    }

    /// <summary>Selected theme token; writes persist and apply the theme.</summary>
    public string SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            var normalized = ThemeService.Normalize(value);
            if (!SetProperty(ref _selectedTheme, normalized))
                return;
            _ = SetThemeAsync(normalized);
        }
    }

    /// <summary>Persisted window width.</summary>
    public int WindowWidth
    {
        get => _windowWidth;
        private set => SetProperty(ref _windowWidth, value);
    }

    /// <summary>Persisted window height.</summary>
    public int WindowHeight
    {
        get => _windowHeight;
        private set => SetProperty(ref _windowHeight, value);
    }

    /// <summary>Persisted window state token.</summary>
    public string WindowStateToken
    {
        get => _windowStateToken;
        private set => SetProperty(ref _windowStateToken, value);
    }

    /// <summary>Whether the operation dock is open.</summary>
    public bool IsOperationDockOpen
    {
        get => _isOperationDockOpen;
        private set
        {
            if (SetProperty(ref _isOperationDockOpen, value))
                OperationDock.IsOpen = value;
        }
    }

    /// <summary>State watch status text.</summary>
    public string StateWatchText
    {
        get => _stateWatchText;
        private set => SetProperty(ref _stateWatchText, value);
    }

    /// <summary>Whether a resync acknowledgement is pending.</summary>
    public bool ResyncPending
    {
        get => _resyncPending;
        private set => SetProperty(ref _resyncPending, value);
    }

    /// <summary>Last state watch/fault text.</summary>
    public string StateErrorText
    {
        get => _stateErrorText;
        private set => SetProperty(ref _stateErrorText, value);
    }

    /// <summary>Route commands.</summary>
    public RelayCommand NavigateOverviewCommand { get; }

    /// <summary>Open the gamepad-friendly shelf.</summary>
    public RelayCommand NavigatePlayCommand { get; }

    /// <summary>Return to the parent of the current game.</summary>
    public RelayCommand ReturnToShelfCommand { get; }

    /// <summary>Library/search route command.</summary>
    public RelayCommand NavigateLibraryCommand { get; }

    /// <summary>Discover route command.</summary>
    public RelayCommand NavigateDiscoverCommand { get; }

    /// <summary>Operations route command.</summary>
    public RelayCommand NavigateOperationsCommand { get; }

    /// <summary>Modules route command.</summary>
    public RelayCommand NavigateModulesCommand { get; }

    ICommand ILibraryNavigation.ManageModulesCommand => NavigateModulesCommand;
    ICommand IDiscoverNavigation.NavigateLibraryCommand => NavigateLibraryCommand;

    /// <summary>Settings route command.</summary>
    public RelayCommand NavigateSettingsCommand { get; }

    /// <summary>Diagnostics route command.</summary>
    public RelayCommand NavigateDiagnosticsCommand { get; }

    /// <summary>Switches between Library management and Play shelf presentation without changing
    /// the persistent Desktop/Play mode or navigation history.</summary>
    public RelayCommand ToggleCatalogModeCommand { get; }

    /// <summary>Explicitly toggles the persistent Desktop/Play presentation mode without changing
    /// the current route, history, parent shelf, selection or query.</summary>
    public RelayCommand TogglePresentationModeCommand { get; }

    /// <summary>Switches the persistent presentation mode while preserving route, history, parent,
    /// selection and query.</summary>
    public async Task SetPresentationModeAsync(string? mode)
    {
        var normalized = ShellPresentationModes.Normalize(mode);
        ApplyPresentationMode(normalized, persist: false);
        ScheduleRefresh();
        await EnqueuePreferenceUpdateAsync(current =>
            string.Equals(current.PresentationMode, normalized, StringComparison.Ordinal)
                ? current
                : current with { PresentationMode = normalized }).ConfigureAwait(true);
    }

    /// <summary>Flips between Desktop and Play presentation without navigating.</summary>
    public Task TogglePresentationModeAsync() =>
        SetPresentationModeAsync(IsPlayMode ? ShellPresentationModes.Desktop : ShellPresentationModes.Play);

    /// <summary>Back command.</summary>
    public RelayCommand BackCommand { get; }

    /// <summary>Forward command.</summary>
    public RelayCommand ForwardCommand { get; }

    /// <summary>Dismiss error banner command.</summary>
    public RelayCommand DismissErrorCommand { get; }

    /// <summary>Explicit daemon start command.</summary>
    public AsyncRelayCommand StartDaemonCommand { get; }

    /// <summary>Explicit graceful daemon restart command.</summary>
    public AsyncRelayCommand RestartDaemonCommand { get; }

    /// <summary>Explicit connection retry command.</summary>
    public AsyncRelayCommand RetryConnectionCommand { get; }

    /// <summary>Toggle dock visibility command.</summary>
    public RelayCommand ToggleOperationDockCommand { get; }

    /// <summary>Last preferences write task.</summary>
    public Task LastPreferenceSave
    {
        get
        {
            lock (_saveLock)
                return _saveTail;
        }
    }

    /// <summary>Binds the platform launcher to the main window.</summary>
    public void AttachTopLevel(TopLevel topLevel)
    {
        ArgumentNullException.ThrowIfNull(topLevel);
        _links.Attach(topLevel);
    }

    /// <summary>Requests a coalesced UI-thread refresh from Core state.</summary>
    public void ScheduleRefresh()
    {
        if (_disposed)
            return;
        if (_gate.CheckAccess)
        {
            RefreshNow();
            return;
        }
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 0)
        {
            _gate.Post(() =>
            {
                Interlocked.Exchange(ref _refreshQueued, 0);
                if (!_disposed)
                    RefreshNow();
            });
        }
    }

    /// <summary>Reports an exception in the shell error banner on the UI thread.</summary>
    public Task ReportErrorAsync(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (_disposed)
            return Task.CompletedTask;
        if (_gate.CheckAccess)
        {
            _shell.ShowError(exception);
            ScheduleRefresh();
            return Task.CompletedTask;
        }
        _gate.Post(() =>
        {
            if (_disposed)
                return;
            _shell.ShowError(exception);
            RefreshNow();
        });
        return Task.CompletedTask;
    }

    /// <summary>Routes to a semantic shell route on the UI thread.</summary>
    public void Navigate(ShellRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        _shell.NavigateTo(route);
        ScheduleRefresh();
    }

    /// <summary>Opens a game workspace route through Core overview selection.</summary>
    public void OpenGame(string gameId)
    {
        _shell.Overview.OpenGame(gameId);
        ScheduleRefresh();
    }

    internal bool SidebarCollapsed => _preferences.SidebarCollapsed;

    internal Task SaveSidebarAsync(bool collapsed) =>
        EnqueuePreferenceUpdateAsync(current => current with { SidebarCollapsed = collapsed });

    private void FindGames(string query)
    {
        Discover.SearchText = query;
        Navigate(new DiscoverRoute());
    }

    private bool OpenLibraryRow(LibraryGameRow row)
    {
        var opened = _shell.OpenLibraryRow(row);
        if (opened)
            ScheduleRefresh();
        return opened;
    }

    private void OnLibraryInstallRequested(LibraryInstallRequest request)
    {
        if (_disposed)
            return;
        if (_gate.CheckAccess)
        {
            ShowLibraryInstall(request);
            return;
        }
        _gate.Post(() =>
        {
            if (!_disposed)
                ShowLibraryInstall(request);
        });
    }

    private void ShowLibraryInstall(LibraryInstallRequest request)
    {
        if (_disposed || ConsentDialog is not null)
            return;
        var action = _shell.CreateLibraryInstall(request);
        var dialog = ConsentDialogViewModel.ForPlanned(
            action,
            _gate,
            CreateError,
            title: $"Install {request.DisplayName}",
            description: "Review the signed module install plan and confirm each required effect explicitly before applying.");
        ShowConsentDialog(dialog);
    }

    private void RequestSurfaceInstall(string surfaceId, string itemId) =>
        RequestSurfacePackage(surfaceId, itemId, remove: false);

    private void RequestSurfaceRemove(string surfaceId, string itemId) =>
        RequestSurfacePackage(surfaceId, itemId, remove: true);

    private void RequestSurfacePackage(string surfaceId, string itemId, bool remove)
    {
        if (_disposed)
            return;
        if (!_gate.CheckAccess)
        {
            _gate.Post(() =>
            {
                if (!_disposed)
                    RequestSurfacePackage(surfaceId, itemId, remove);
            });
            return;
        }
        if (ConsentDialog is not null || HasPromptDialog)
            return;
        SurfacePackageReview? review;
        ApiError? error;
        var accepted = remove
            ? _shell.TryCreateSurfaceRemove(surfaceId, itemId, out review, out error)
            : _shell.TryCreateSurfaceInstall(surfaceId, itemId, out review, out error);
        if (!accepted || review is null)
        {
            if (error is not null)
                _shell.ShowError(error);
            ScheduleRefresh();
            return;
        }
        var (title, description) = SurfacePackageConsentText(review);
        var dialog = ConsentDialogViewModel.ForPlanned(
            review.Action,
            _gate,
            CreateError,
            title: title,
            description: description);
        dialog.OperationStarted += session => _ = ObserveSurfacePackageTerminalAsync(session);
        ShowConsentDialog(dialog);
    }

    private static (string Title, string Description) SurfacePackageConsentText(SurfacePackageReview review)
    {
        var item = review.ItemTitle;
        var target = review.Target;
        if (review.IsRemove)
        {
            return (
                $"Remove {item} from {target}",
                $"Review the removal plan for {item} from {target}. This deletes the exact installed build; confirm each required effect explicitly before applying.");
        }
        if (string.IsNullOrWhiteSpace(target))
        {
            return review.IsUpdate
                ? ($"Update {item}",
                    $"Review the update plan for {item}. The newer build is installed alongside the existing version, preserving current pins; confirm each required effect explicitly before applying.")
                : ($"Install {item}",
                    $"Review the install plan for {item} and confirm each required effect explicitly before applying.");
        }
        return review.IsUpdate
            ? ($"Update {item} for {target}",
                $"Review the update plan for {item} for {target}. The newer build is installed alongside the existing version, preserving current pins; confirm each required effect explicitly before applying.")
            : ($"Install {item} for {target}",
                $"Review the install plan for {item} for {target} and confirm each required effect explicitly before applying.");
    }

    private async Task ObserveSurfacePackageTerminalAsync(OperationSession session)
    {
        try
        {
            await session.WaitForTerminalAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return;
        }
        if (_disposed)
            return;
        var outcome = session.TypedOutcome as OperationOutcome<bool>;
        var error = session.Error ?? outcome?.Error;
        var succeeded = error is null
            && (outcome is { IsSuccess: true, Value: true }
                || (outcome is null && session.Status == OperationStatus.Succeeded));
        if (succeeded)
        {
            try
            {
                await _shell.Library.RefreshAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
            {
                await ReportErrorAsync(exception).ConfigureAwait(false);
            }
            if (!_disposed)
                ScheduleRefresh();
            return;
        }
        if (error is not null)
        {
            _gate.Post(() =>
            {
                if (_disposed)
                    return;
                _shell.ShowError(error);
                ScheduleRefresh();
            });
        }
    }

    private void OnModuleUnsandboxedRequested(ModuleUnsandboxedRequest request)
    {
        if (_disposed)
            return;
        if (_gate.CheckAccess)
        {
            ShowModuleUnsandboxed(request);
            return;
        }
        _gate.Post(() =>
        {
            if (!_disposed)
                ShowModuleUnsandboxed(request);
        });
    }

    private void ShowModuleUnsandboxed(ModuleUnsandboxedRequest request)
    {
        if (_disposed || ConsentDialog is not null || HasPromptDialog)
            return;
        var isGrant = request.Action == ModuleUnsandboxedAction.Grant;
        var action = isGrant
            ? _shell.ModuleActions.CreateUnsandboxedGrant(request.ModuleId)
            : _shell.ModuleActions.CreateUnsandboxedRevoke(request.ModuleId);
        var dialog = ConsentDialogViewModel.ForModuleUnsandboxed(
            action,
            _gate,
            CreateError,
            title: isGrant
                ? $"Grant unsandboxed execution to {request.ModuleId}"
                : $"Revoke unsandboxed grant from {request.ModuleId}",
            description: isGrant
                ? "Review the unsandboxed execution plan, acknowledge the exact plan hash and confirm each required Write and Execute effect before applying."
                : "Review the unsandboxed revocation plan, acknowledge the exact plan hash and confirm each required Write and Execute effect before applying.");
        dialog.OperationStarted += session => _ = ObserveModuleUnsandboxedTerminalAsync(session);
        ShowConsentDialog(dialog);
    }

    private async Task ObserveModuleUnsandboxedTerminalAsync(OperationSession session)
    {
        try
        {
            await session.WaitForTerminalAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return;
        }
        if (_disposed)
            return;
        _gate.Post(() =>
        {
            if (_disposed)
                return;
            var typed = session.TypedOutcome as OperationOutcome<ModuleUnsandboxedOutcome>;
            var outcome = typed?.Value;
            var error = session.Error ?? typed?.Error;
            Modules.ShowUnsandboxedOutcome(outcome, error);
            _ = RefreshModulesAfterUnsandboxedMutationAsync();
        });
    }

    private async Task RefreshModulesAfterUnsandboxedMutationAsync()
    {
        try
        {
            await _shell.Modules.RefreshAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
        {
            await ReportErrorAsync(exception).ConfigureAwait(true);
        }
        if (!_disposed)
            ScheduleRefresh();
    }

    /// <summary>Starts explicit daemon start; Core maps missing launcher/incompatible outcome to typed state.</summary>
    public async Task StartDaemonAsync()
    {
        var wasConnected = _shell.Session.State is DaemonConnectionState.Ready or DaemonConnectionState.Draining;
        var transitionsBefore = Volatile.Read(ref _connectionTransitionSequence);
        try
        {
            await _shell.Session.StartAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await ReportErrorAsync(exception).ConfigureAwait(true);
        }
        await RefreshRouteAfterConnectionAsync(wasConnected, transitionsBefore).ConfigureAwait(true);
    }

    /// <summary>Explicit graceful restart for a restart-required endpoint, using Core's safe stop/start.</summary>
    public async Task RestartDaemonAsync()
    {
        var wasConnected = _shell.Session.State is DaemonConnectionState.Ready or DaemonConnectionState.Draining;
        var transitionsBefore = Volatile.Read(ref _connectionTransitionSequence);
        try
        {
            await _shell.Session.RestartAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await ReportErrorAsync(exception).ConfigureAwait(true);
        }
        await RefreshRouteAfterConnectionAsync(wasConnected, transitionsBefore).ConfigureAwait(true);
    }

    /// <summary>Explicitly re-probes/connects the session without implicit daemon restart.</summary>
    public async Task RetryConnectionAsync()
    {
        var wasConnected = _shell.Session.State is DaemonConnectionState.Ready or DaemonConnectionState.Draining;
        var transitionsBefore = Volatile.Read(ref _connectionTransitionSequence);
        try
        {
            await _shell.Session.ConnectAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await ReportErrorAsync(exception).ConfigureAwait(true);
        }
        await RefreshRouteAfterConnectionAsync(wasConnected, transitionsBefore).ConfigureAwait(true);
    }

    private async Task RefreshRouteAfterConnectionAsync(bool wasConnected, int transitionsBefore)
    {
        if (_shell.Session.State is DaemonConnectionState.Ready or DaemonConnectionState.Draining
            && wasConnected
            && Volatile.Read(ref _connectionTransitionSequence) == transitionsBefore)
        {
            try
            {
                // Core's shell refreshes on every Ready/Draining transition. Only a Start/Retry
                // invoked while already connected without a transition needs an explicit refresh.
                await _shell.RefreshCurrentRouteAsync().ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                await ReportErrorAsync(exception).ConfigureAwait(true);
            }
        }
        ScheduleRefresh();
    }

    /// <summary>Refreshes the active route through Core.</summary>
    public async Task RefreshCurrentRouteAsync()
    {
        try
        {
            await _shell.RefreshCurrentRouteAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await ReportErrorAsync(exception).ConfigureAwait(true);
        }
        ScheduleRefresh();
    }

    /// <summary>Dismisses the current shell error banner.</summary>
    public void DismissError()
    {
        _shell.DismissError();
        ScheduleRefresh();
    }

    /// <summary>Opens the launch plan/consent dialog for the workspace default launch command. If
    /// no target is selected, forwards to Core's read-only preview so its typed error is shown and
    /// no consent dialog is opened.</summary>
    public async Task LaunchSelectedGameAsync()
    {
        if (_disposed || ConsentDialog is not null)
            return;
        var command = _shell.GameWorkspace.DefaultLaunchCommand;
        if (command is null)
        {
            try
            {
                await _shell.GameWorkspace.PreviewLaunchAsync().ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                await ReportErrorAsync(exception).ConfigureAwait(true);
            }
            ScheduleRefresh();
            return;
        }
        ShowLaunchPlan(command);
    }

    private void ShowLaunchPlan(LaunchCommand command)
    {
        if (_disposed || ConsentDialog is not null || HasPromptDialog)
            return;
        var action = _shell.GameActions.CreateLaunch(command);
        var dialog = ConsentDialogViewModel.ForPlanned(
            action,
            _gate,
            CreateError,
            title: $"Launch {command.GameId}",
            description: "Review the launch plan and confirm each required effect explicitly before applying.");
        ShowConsentDialog(dialog);
    }

    /// <summary>Shows a consent dialog and begins its automatic read-only planning when planned.
    /// Only the dialog's own Plan/Apply commands can execute effects after explicit confirmation.</summary>
    public void ShowConsentDialog(ConsentDialogViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        if (_disposed)
            return;
        if (_consentDialog is not null)
            return;
        ConsentDialog = dialog;
        dialog.Closed += () => OnConsentDialogClosed(dialog);
        OnPropertyChanged(nameof(ConsentDialog));
        OnPropertyChanged(nameof(HasConsentDialog));
        _ = dialog.BeginPlanningAsync();
    }

    /// <summary>Persists and applies a theme choice.</summary>
    public async Task SetThemeAsync(string themeId)
    {
        var normalized = ThemeService.Normalize(themeId);
        _theme.Apply(normalized, Application.Current);
        _selectedTheme = normalized;
        OnPropertyChanged(nameof(SelectedTheme));
        await EnqueuePreferenceUpdateAsync(
            current => current with { ThemeId = normalized }).ConfigureAwait(true);
    }

    /// <summary>Persists window size and state preferences. Called on close; tests await directly.</summary>
    public Task UpdateWindowPreferencesAsync(double width, double height, string windowStateToken)
    {
        var widthValue = (int)Math.Round(double.IsFinite(width) ? width : 1280);
        var heightValue = (int)Math.Round(double.IsFinite(height) ? height : 800);
        var state = windowStateToken is "normal" or "maximized" or "minimized"
            ? windowStateToken
            : "normal";
        WindowWidth = widthValue is >= 320 and <= 10000 ? widthValue : 1280;
        WindowHeight = heightValue is >= 240 and <= 10000 ? heightValue : 800;
        WindowStateToken = state;
        return EnqueuePreferenceUpdateAsync(current => current with
        {
            WindowWidth = WindowWidth,
            WindowHeight = WindowHeight,
            WindowState = WindowStateToken,
        });
    }

    /// <summary>Persists operation dock visibility.</summary>
    public Task SetOperationDockOpenAsync(bool open)
    {
        IsOperationDockOpen = open;
        return EnqueuePreferenceUpdateAsync(current => current with { OperationDockOpen = open });
    }

    /// <summary>Awaits all queued preference writes.</summary>
    public async Task FlushPreferencesAsync()
    {
        while (true)
        {
            Task pending;
            lock (_saveLock)
                pending = _saveTail;
            try
            {
                await pending.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
            lock (_saveLock)
            {
                if (ReferenceEquals(pending, _saveTail))
                    return;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DesktopViews.Select(null);
        _shell.PropertyChanged -= OnShellPropertyChanged;
        _shell.Overview.Changed -= OnCoreChanged;
        _shell.GameWorkspace.Changed -= OnCoreChanged;
        _shell.Library.Changed -= OnCoreChanged;
        Library.PropertyChanged -= OnLibraryPropertyChanged;
        Presentation.Dispose();
        _shell.Library.InstallRequested -= OnLibraryInstallRequested;
        _shell.Modules.Changed -= OnCoreChanged;
        _shell.Modules.UnsandboxedRequested -= OnModuleUnsandboxedRequested;
        _shell.OperationsList.Changed -= OnCoreChanged;
        _shell.Settings.Changed -= OnCoreChanged;
        _shell.Doctor.Changed -= OnCoreChanged;
        _shell.Doctor.Diagnostics.Changed -= OnCoreChanged;
        _shell.Navigation.Changed -= OnCoreChanged;
        _shell.Session.Changed -= OnCoreChanged;
        _shell.Session.StateChanged -= OnSessionStateChanged;
        _shell.PromptQueue.Changed -= OnCoreChanged;
        _shell.Operations.SessionChanged -= OnBoardSessionChanged;
        _shell.Operations.PromptAvailable -= OnBoardPromptAvailable;
        _shell.Operations.PromptResolved -= OnBoardPromptResolved;
        _shell.Operations.Terminal -= OnBoardTerminal;
        _shell.Operations.Faulted -= OnBoardFaulted;
        if (_shell.State is { } state)
        {
            state.StatusChanged -= OnStateStatusChanged;
            state.Faulted -= OnStateFaulted;
            state.ResyncAcknowledged -= OnResyncAcknowledged;
            state.ResyncAcknowledgementFailed -= OnResyncAcknowledgementFailed;
            state.WatchError -= OnStateFaulted;
        }
        foreach (var session in _observedSessions.Values)
            session.Changed -= OnCoreChanged;
        _observedSessions.Clear();
        var consent = _consentDialog;
        _consentDialog = null;
        consent?.Dispose();
        _promptDialog?.Clear();
        _promptDialog = null;
        DetachNativeSurface(notify: false);
        _gate.Dispose();
    }

    /// <summary>Refreshes all App projections from Core state. Runs only on the UI thread.</summary>
    public void RefreshNow()
    {
        if (_disposed)
            return;
        if (Interlocked.Exchange(ref _refreshing, 1) != 0)
            return;
        try
        {
            RefreshCore();
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    private void RefreshCore()
    {
        var session = _shell.Session;
        ConnectionState = session.State;
        ConnectionText = session.State switch
        {
            DaemonConnectionState.Ready => "Connected",
            DaemonConnectionState.Draining => "Draining for update",
            DaemonConnectionState.Connecting => "Connecting...",
            DaemonConnectionState.RestartRequired => "Restart required",
            DaemonConnectionState.Unavailable => "Daemon unavailable",
            _ => "Stopped",
        };
        ConnectionTone = Rook.Desktop.Sdk.Presentation.Tone(StatusPresentation.FromDaemonConnection(session.State));
        ConnectionObservedAt = Rook.Desktop.Sdk.Presentation.Timestamp(session.ObservedAt);
        ConnectionEndpoint = session.Status?.Endpoint ?? string.Empty;
        ConnectionDaemonVersion = session.Status?.Snapshot?.DaemonVersion ?? string.Empty;
        ConnectionError = CreateError(session.Error);
        ShowConnectionActions = session.State is
            DaemonConnectionState.Unavailable
            or DaemonConnectionState.RestartRequired
            or DaemonConnectionState.Stopped;
        IsDaemonUnavailable = session.State is
            DaemonConnectionState.Unavailable
            or DaemonConnectionState.RestartRequired
            or DaemonConnectionState.Stopped;
        CanStartDaemon = session.State is
            DaemonConnectionState.Unavailable
            or DaemonConnectionState.Stopped;
        CanRestartDaemon = session.State == DaemonConnectionState.RestartRequired;
        CanRetryConnection = session.State is not DaemonConnectionState.Connecting;

        var route = _shell.CurrentRoute;
        var previousRoute = _observedRoute;
        _observedRoute = route;
        RouteToken = ShellRouteCodec.ToToken(route);
        IsOverviewActive = route is OverviewRoute;
        if (route is GameRoute or GameContentRoute && !IsGameActive)
        {
            _gameFromPlay = IsPlayActive;
            _gameParentSurfaceId = previousRoute is SurfaceRoute parentSurface
                ? parentSurface.SurfaceId
                : null;
        }
        var wasPlaying = IsPlayActive;
        IsPlayMode = _presentationMode == ShellPresentationModes.Play;
        var libraryRoute = route is LibraryRoute;
        IsLibraryRouteActive = libraryRoute;
        IsPlayActive = libraryRoute && IsPlayMode && !_showLibraryManagement && !IsDaemonUnavailable;
        IsGameActive = route is GameRoute or GameContentRoute;
        IsLibraryActive = libraryRoute && (!IsPlayMode || _showLibraryManagement);
        IsDiscoverActive = route is DiscoverRoute;
        IsSurfaceActive = route is SurfaceRoute && !IsDaemonUnavailable;
        OnPropertyChanged(nameof(InLibrary));
        OnPropertyChanged(nameof(LibraryRootSelected));
        IsModulesActive = route is ModulesRoute;
        IsOperationsActive = route is OperationsRoute;
        IsSettingsActive = route is SettingsRoute;
        IsDiagnosticsActive = route is DiagnosticsRoute;
        CanGoBack = _shell.Navigation.CanGoBack;
        CanGoForward = _shell.Navigation.CanGoForward;
        OnPropertyChanged(nameof(CollectionPath));
        RefreshSurfaceProjection(route);
        RouteTitle = IsPlayActive
            ? "Play"
            : route is SurfaceRoute surfaceRoute
                ? (SurfaceRouting.FindScreen(_shell.Library.Surfaces, surfaceRoute.SurfaceId) is { } activeSurface
                    ? SurfaceNavItem.DisplayTitle(activeSurface)
                    : "Surface")
                : SectionName(route);

        ErrorBanner = CreateError(_shell.ErrorBanner);
        HasErrorBanner = ErrorBanner is not null;

        var state = _shell.State;
        StateWatchText = state?.Status.ToString() ?? string.Empty;
        ResyncPending = state?.ResyncAcknowledgementPending ?? false;
        StateErrorText = state is null
            ? string.Empty
            : state.ResyncAcknowledgementError is { } resyncError
                ? $"{resyncError.Code}: {resyncError.Message}"
                : state.LastFault is { } fault
                    ? $"{fault.Code}: {fault.Message}"
                    : string.Empty;

        Overview.Refresh();
        Workspace.Refresh();
        Library.Refresh();
        if (!wasPlaying && IsPlayActive)
            Presentation.Refresh();
        Discover.Refresh();
        Operations.Refresh();
        Modules.Refresh();
        DesktopViews.Select(IsModulesActive ? _shell.Modules.SelectedModule : null);
        RefreshSidebar();
        Settings.Refresh();
        Doctor.Refresh();
        SyncSessionSubscriptions(_shell.Operations.Sessions);
        OperationDock.Refresh();
        _promptDialog?.Update(_shell.PromptQueue.Current);
        HasPromptDialog = _promptDialog?.IsOpen ?? false;
        if (_consentDialog is not null)
            _consentDialog.Refresh();
        OnAllPropertiesChanged();
    }

    private void SyncSessionSubscriptions(IReadOnlyList<OperationSession> sessions)
    {
        var alive = new HashSet<string>(sessions.Select(session => session.OperationId), StringComparer.Ordinal);
        foreach (var pair in _observedSessions.ToArray())
        {
            if (alive.Contains(pair.Key))
                continue;
            pair.Value.Changed -= OnCoreChanged;
            _observedSessions.Remove(pair.Key);
        }
        foreach (var session in sessions)
        {
            if (_observedSessions.ContainsKey(session.OperationId))
                continue;
            _observedSessions[session.OperationId] = session;
            session.Changed += OnCoreChanged;
        }
    }

    private void OnConsentDialogClosed(ConsentDialogViewModel dialog)
    {
        if (!ReferenceEquals(_consentDialog, dialog))
            return;
        ConsentDialog = null;
        OnPropertyChanged(nameof(ConsentDialog));
        OnPropertyChanged(nameof(HasConsentDialog));
        dialog.Dispose();
        ScheduleRefresh();
    }

    private async Task AnswerPromptAsync(string operationId, string promptId, PromptAnswer answer)
    {
        try
        {
            await _shell.Operations.AnswerPromptAsync(operationId, promptId, answer).ConfigureAwait(true);
        }
        catch (ApiException exception) when (
            exception.Error.Code is ApiErrorCodes.PromptStale
                or ApiErrorCodes.PromptNotFound
                or ApiErrorCodes.OperationFinished)
        {
            _shell.ShowError(exception);
            throw;
        }
        finally
        {
            ScheduleRefresh();
        }
    }

    private ErrorViewModel? CreateError(PresentedError? error) =>
        error is null ? null : ErrorViewModel.From(error, action => CreateActionCommand(action, error.Code));

    private ICommand? CreateActionCommand(PresentedAction action, string errorCode)
    {
        if (action is null)
            return null;
        return action.Kind switch
        {
            PresentedActionKinds.StartDaemon => new AsyncRelayCommand(StartDaemonAsync),
            PresentedActionKinds.RestartDaemon => new AsyncRelayCommand(RestartDaemonAsync),
            PresentedActionKinds.Retry when errorCode is ModuleErrorCodes.RegistryUnavailable
                or ModuleErrorCodes.CatalogUnavailable => new AsyncRelayCommand(RefreshCurrentRouteAsync),
            PresentedActionKinds.Retry => new AsyncRelayCommand(RetryConnectionAsync),
            PresentedActionKinds.RefreshState
                or PresentedActionKinds.ResetPagination
                or PresentedActionKinds.ReattachOperation
                or PresentedActionKinds.WaitForOperations => new AsyncRelayCommand(RefreshCurrentRouteAsync),
            PresentedActionKinds.ReviewPlan => new AsyncRelayCommand(
                async () =>
                {
                    if (_consentDialog is { } dialog)
                        await dialog.PlanAsync().ConfigureAwait(true);
                    else
                        await RefreshCurrentRouteAsync().ConfigureAwait(true);
                }),
            PresentedActionKinds.DismissPrompt => TryGetPromptIds(action, out _, out _)
                ? new RelayCommand(() => DismissPrompt(action))
                : null,
            PresentedActionKinds.OpenStatus or PresentedActionKinds.OpenDiagnostics =>
                new RelayCommand(() => Navigate(new DiagnosticsRoute())),
            _ => null,
        };
    }

    private static bool TryGetPromptIds(
        PresentedAction action,
        out string operationId,
        out string promptId)
    {
        operationId = string.Empty;
        promptId = string.Empty;
        if (action.OperationId is not { Length: > 0 } operation
            || string.IsNullOrWhiteSpace(operation))
        {
            return false;
        }
        if (action.Parameters is null
            || !action.Parameters.TryGetValue("promptId", out var prompt)
            || string.IsNullOrWhiteSpace(prompt))
        {
            return false;
        }
        operationId = operation;
        promptId = prompt;
        return true;
    }

    private void DismissPrompt(PresentedAction action)
    {
        if (!TryGetPromptIds(action, out var operationId, out var promptId))
            return;
        _shell.PromptQueue.Remove(operationId, promptId);
        ScheduleRefresh();
    }

    private void NavigateAction(Action action)
    {
        action();
        ScheduleRefresh();
    }

    private async Task EnqueuePreferenceUpdateAsync(
        Func<DesktopPreferences, DesktopPreferences> update)
    {
        Task task;
        lock (_saveLock)
        {
            task = SavePreferencesCoreAsync(_saveTail, update);
            _saveTail = task;
        }
        await task.ConfigureAwait(true);
    }

    private async Task SavePreferencesCoreAsync(
        Task previous,
        Func<DesktopPreferences, DesktopPreferences> update)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
        try
        {
            var saved = await _preferencesStore.UpdateAsync(update, CancellationToken.None)
                .ConfigureAwait(false);
            _gate.Post(() =>
            {
                if (_disposed)
                    return;
                _preferences = saved;
                SyncPreferenceFields(saved);
            });
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var presented = ErrorPresenter.Present(exception);
            _gate.Post(() =>
            {
                if (_disposed)
                    return;
                _shell.ShowError(presented);
                RefreshNow();
            });
        }
    }

    private void SyncPreferenceFields(DesktopPreferences preferences)
    {
        _selectedTheme = ThemeService.Normalize(preferences.ThemeId);
        OnPropertyChanged(nameof(SelectedTheme));
        WindowWidth = preferences.WindowWidth;
        WindowHeight = preferences.WindowHeight;
        WindowStateToken = preferences.WindowState;
        IsOperationDockOpen = preferences.OperationDockOpen;
    }

    private void OnCoreChanged() => ScheduleRefresh();

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e) => ScheduleRefresh();

    private void OnSessionStateChanged(DaemonConnectionState state)
    {
        if (state is DaemonConnectionState.Ready or DaemonConnectionState.Draining)
            Interlocked.Increment(ref _connectionTransitionSequence);
        ScheduleRefresh();
    }

    private void OnBoardSessionChanged(OperationSession session) => ScheduleRefresh();

    private void OnBoardPromptAvailable(OperationSession session, PendingPrompt prompt) => ScheduleRefresh();

    private void OnBoardPromptResolved(string operationId, string promptId) => ScheduleRefresh();

    private void OnBoardTerminal(OperationSession session) => ScheduleRefresh();

    private void OnBoardFaulted(OperationSession session) => ScheduleRefresh();

    private void OnStateStatusChanged(StateWatchStatus status) => ScheduleRefresh();

    private void OnStateFaulted(ApiError error) => ScheduleRefresh();

    private void OnResyncAcknowledged(AcknowledgeResyncReply reply) => ScheduleRefresh();

    private void OnResyncAcknowledgementFailed(ApiError error) => ScheduleRefresh();
}
