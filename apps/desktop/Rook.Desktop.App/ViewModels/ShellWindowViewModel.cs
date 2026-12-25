using System.ComponentModel;
using System.Text;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Platform;
using Rook.Desktop.App.Theme;
using Rook.Desktop.App.Threading;
using Rook.Desktop.Core.Consent;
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
public sealed partial class ShellWindowViewModel : ObservableObject, IDisposable, ILibraryNavigation, IDiscoverNavigation
{
    private readonly ShellViewModel _shell;
    private readonly IDesktopPreferencesStore _preferencesStore;
    private readonly ThemeService _theme;
    private readonly UiThreadGate _gate;
    private readonly ExternalLinkService _links;
    private readonly object _saveLock = new();
    private ShellRoute _observedRoute = new LibraryRoute();
    private string? _gameParentSurfaceId;
    private Task _saveTail = Task.CompletedTask;
    private DesktopPreferences _preferences;
    private bool _detailedReview;
    [Flags]
    private enum Pending
    {
        Shell = 1, Overview = 2, Workspace = 4, Library = 8, Modules = 16,
        Operations = 32, Settings = 64, Doctor = 128,
        All = Shell | Overview | Workspace | Library | Modules | Operations | Settings | Doctor,
    }

    private int _pending;
    internal event Action? LayoutChanged;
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
    private bool _isModulesActive;
    private bool _isOperationsActive;
    private bool _isSettingsActive;
    private bool _isDiagnosticsActive;
    private string _routeToken = string.Empty;
    private string _routeTitle = string.Empty;
    private bool _hasErrorBanner;
    private bool _hasConsentDialog;
    private bool _hasPromptDialog;
    private string _selectedTheme = "system";
    private string _selectedGlyphStyle = ShellAppearance.RegularGlyphStyle;
    private bool _animateGlyphs = true;
    private string _selectedAccent = ShellAppearance.EmberAccent;
    private LayoutPreferences _layout = new();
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
    private SurfaceFormViewModel? _surfaceForm;
    private bool _hasSurfaceForm;
    private Control? _reviewContent;
    private bool _hasReview;
    private CancellationTokenSource? _reviewCancellation;
    private readonly SemaphoreSlim _reviewGate = new(1, 1);
    private readonly IDesktopReviewHost _reviewHost;
    private bool _exchangeConsentActive;
    private TaskCompletionSource<SurfaceExchangeResult?>? _exchangeCompletion;
    private bool _nativeSurfaceSyncDeferred;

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
        _detailedReview = initialPreferences.DetailedReview;
        _theme = theme;
        _gate = gate;
        _links = externalLinks;
        _desktopSurfaces = desktopSurfaces?.ToArray() ?? [];
        _reviewHost = new ReviewHost(this);
        DesktopViews = new DesktopViewSession(shell, _desktopSurfaces, id => Navigate(new SurfaceRoute(id)));
        _selectedTheme = ThemeService.Normalize(initialPreferences.ThemeId);
        _selectedGlyphStyle = ShellAppearance.NormalizeGlyphStyle(initialPreferences.SelectedGlyphStyle);
        _animateGlyphs = initialPreferences.AnimateGlyphs;
        _selectedAccent = ShellAppearance.NormalizeAccent(initialPreferences.SelectedAccent);
        _layout = initialPreferences.Layout;
        _windowWidth = initialPreferences.WindowWidth;
        _windowHeight = initialPreferences.WindowHeight;
        _windowStateToken = initialPreferences.WindowState;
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
            shell.Library,
            ScheduleRefresh,
            ReportErrorAsync,
            CreateError,
            moduleId => _shell.Modules.RequestUnsandboxedGrant(moduleId),
            moduleId => _shell.Modules.RequestUnsandboxedRevoke(moduleId),
            InstallOffer, ChangePackage);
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
        Workspace.Actions = new WorkspaceActions(
            Workspace,
            shell,
            _gate,
            CreateError,
            dialog =>
            {
                if (_disposed || ConsentDialog is not null || HasPromptDialog)
                    return false;
                ShowConsentDialog(dialog);
                return ReferenceEquals(ConsentDialog, dialog);
            },
            ScheduleRefresh);
        Discover = new DiscoverScreenViewModel(
            shell.Library,
            OpenLibraryRow,
            () => _shell.RefreshCurrentRouteAsync(),
            ScheduleRefresh,
            ReportErrorAsync,
            CreateError,
            InstallOffer,
            OpenLibraryManagement,
            query =>
            {
                Modules.SearchText = query;
                Navigate(new ModulesRoute());
                _ = Modules.SelectTabAsync(ModulesTab.Registry);
            },
            AddLocalGameAsync);
        Presentation = new Rook.Desktop.Play.PlayModule(
            new LibraryPresentationContext(Library, shell.GameActions.LaunchTargets, QuickPlay, AddFirstInstance));
        Surface = new SurfaceScreenViewModel(OpenGame, RefreshCurrentRouteAsync, OpenSurfaceForm);
        CatalogSections = new SurfaceScreenViewModel(OpenGame, RefreshCurrentRouteAsync, OpenSurfaceForm);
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
        Operations.Names = new OperationNames
        {
            Game = game => Library.Shortcuts.FirstOrDefault(row => row.NavigationId == game),
            Target = (game, target) => Workspace.GameId == game
                ? Workspace.Targets.FirstOrDefault(row => row.Id == target)?.Name : null,
        };
        OperationDock = new OperationDockViewModel(
            shell.Operations,
            externalLinks,
            ReportErrorAsync,
            ScheduleRefresh) { Names = Operations.Names };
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
        TogglePresentationModeCommand = new RelayCommand(() => _ = TogglePresentationModeAsync());
        BackCommand = new RelayCommand(() => NavigateAction(_shell.Back), () => CanGoBack);
        ForwardCommand = new RelayCommand(() => NavigateAction(_shell.Forward), () => CanGoForward);
        DismissErrorCommand = new RelayCommand(DismissError);
        StartDaemonCommand = new AsyncRelayCommand(StartDaemonAsync, () => CanStartDaemon);
        RestartDaemonCommand = new AsyncRelayCommand(RestartDaemonAsync, () => CanRestartDaemon);
        RetryConnectionCommand = new AsyncRelayCommand(RetryConnectionAsync, () => CanRetryConnection);

        shell.PropertyChanged += OnShellPropertyChanged;
        shell.Overview.Changed += OnOverviewChanged;
        shell.GameWorkspace.Changed += OnWorkspaceChanged;
        shell.Library.Changed += OnLibraryChanged;
        shell.Library.InstallRequested += OnLibraryInstallRequested;
        shell.Modules.Changed += OnModulesChanged;
        shell.Modules.UnsandboxedRequested += OnModuleUnsandboxedRequested;
        shell.OperationsList.Changed += OnOperationsChanged;
        shell.Settings.Changed += OnSettingsChanged;
        shell.Doctor.Changed += OnDoctorChanged;
        shell.Doctor.Diagnostics.Changed += OnDoctorChanged;
        shell.Navigation.Changed += OnCoreChanged;
        shell.Session.Changed += OnCoreChanged;
        shell.Session.StateChanged += OnSessionStateChanged;
        shell.PromptQueue.Changed += OnCoreChanged;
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

    /// <summary>Persisted shell layout customization, independent of Library view preferences.</summary>
    public LayoutPreferences LayoutPreferences => _layout;

    /// <summary>Whether shell-triggered effectful actions show the technical detailed review
    /// instead of the default plain confirmation. Off by default and persisted locally.</summary>
    public bool DetailedReview => _detailedReview;

    /// <summary>Persists the detailed review opt-in and updates any open consent dialog.</summary>
    public async Task SetDetailedReviewAsync(bool detailed)
    {
        if (_disposed)
            return;
        if (_detailedReview != detailed)
        {
            _detailedReview = detailed;
            _preferences = _preferences with { DetailedReview = detailed };
            OnPropertyChanged(nameof(DetailedReview));
            ConsentDialog?.SetDetailedReview(detailed);
        }
        await EnqueuePreferenceUpdateAsync(
            current => current with { DetailedReview = detailed }).ConfigureAwait(true);
    }

    /// <summary>Persists customized shell visibility overrides and placement order.</summary>
    public void CustomizeLayout(string[] visibility, string[] order)
    {
        ArgumentNullException.ThrowIfNull(visibility);
        ArgumentNullException.ThrowIfNull(order);
        SaveLayout(_layout with { VisibilityOverrides = visibility, PlacementOrder = order });
    }

    /// <summary>Clears shell layout customization while preserving Library view preferences.</summary>
    public void ResetLayout() =>
        SaveLayout(_layout with { VisibilityOverrides = [], PlacementOrder = [], FoldedGroups = [] });

    /// <summary>Toggles a module group's folded state in the expanded rail.</summary>
    public void FoldGroup(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;
        var groups = _layout.FoldedGroups;
        SaveLayout(_layout with
        {
            FoldedGroups = groups.Contains(key)
                ? groups.Where(item => item != key).ToArray()
                : [.. groups, key],
        });
    }

    private void SaveLayout(LayoutPreferences next)
    {
        var changed = !_layout.Equals(next);
        _layout = next;
        if (changed)
            OnPropertyChanged(nameof(LayoutPreferences));
        _ = EnqueuePreferenceUpdateAsync(current => current with { Layout = next });
    }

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

    /// <summary>Active host form or read-only item details, or null when closed.</summary>
    public SurfaceFormViewModel? SurfaceForm
    {
        get => _surfaceForm;
        private set
        {
            if (ReferenceEquals(_surfaceForm, value))
                return;
            if (_surfaceForm is not null)
            {
                _surfaceForm.ReviewRequested -= OnSurfaceFormReviewRequested;
                _surfaceForm.Cancelled -= OnSurfaceFormCancelled;
            }
            _surfaceForm = value;
            if (value is not null)
            {
                value.ReviewRequested += OnSurfaceFormReviewRequested;
                value.Cancelled += OnSurfaceFormCancelled;
            }
            OnPropertyChanged();
            HasSurfaceForm = value is not null;
        }
    }

    /// <summary>Whether the shell form overlay is open.</summary>
    public bool HasSurfaceForm
    {
        get => _hasSurfaceForm;
        private set => SetProperty(ref _hasSurfaceForm, value);
    }

    /// <summary>Module-authored review content shown by a trusted companion through the host
    /// overlay, or null when no review is pending.</summary>
    public Control? ReviewContent
    {
        get => _reviewContent;
        private set => SetProperty(ref _reviewContent, value);
    }

    /// <summary>Whether the host review overlay is open.</summary>
    public bool HasReview
    {
        get => _hasReview;
        private set => SetProperty(ref _hasReview, value);
    }

    /// <summary>Dismisses the active module review without approving its content.</summary>
    public void CancelReview()
    {
        if (!_gate.CheckAccess)
        {
            _gate.Post(CancelReview);
            return;
        }
        _reviewCancellation?.Cancel();
    }

    /// <summary>Sections supplied alongside the catalog surface, rendered in Library.</summary>
    public SurfaceScreenViewModel CatalogSections { get; }

    /// <summary>The authoritative module-supplied catalog surface, when present.</summary>
    public ModuleSurface? CatalogSurface => SurfaceRouting.Catalog(_shell.Library.Surfaces);

    /// <summary>Whether the shell has a module-supplied catalog mapped to Library/Play.</summary>
    public bool HasCatalogSurface => CatalogSurface is not null;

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

    internal string? ContentRouteInstance => (_shell.CurrentRoute as GameContentRoute)?.InstanceId;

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
        DiscoverRoute => "Add games",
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
            var previous = SurfaceScreens;
            SurfaceScreens = screens.Select(screen =>
            {
                var companion = Companion(screen.Id);
                return previous.FirstOrDefault(item => ReferenceEquals(item.Companion, companion) && item.Matches(screen))
                    ?? new SurfaceNavItem(screen, id => Navigate(new SurfaceRoute(id))) { Companion = companion };
            }).ToArray();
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
                Surface.Project(active, active: true);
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
                DetachNativeSurface();
            }
            else
            {
                Surface.ShowLoading(activeRoute.SurfaceId);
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
            CatalogSections.Project(catalog, active: true);
        else
        {
            CatalogSections.Deactivate();
        }
    }

    private void SyncNativeSurface(ModuleSurface surface)
    {
        var factory = FindDesktopSurface(surface);
        if (factory is null)
        {
            if (_nativeSurfaceView is not null && HasLiveModalReview)
            {
                _nativeSurfaceSyncDeferred = true;
                return;
            }
            DetachNativeSurface();
            return;
        }
        if (ReferenceEquals(_nativeSurfaceFactory, factory)
            && ReferenceEquals(_nativeSurfaceSnapshot, surface))
        {
            return;
        }
        if (_nativeSurfaceView is not null && HasLiveModalReview)
        {
            _nativeSurfaceSyncDeferred = true;
            return;
        }
        DetachNativeSurface();
        try
        {
            var view = factory.CreateView(CreateSurfaceContext(surface, factory));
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

    private bool HasLiveModalReview =>
        _reviewContent is not null || _exchangeConsentActive;

    private DesktopSurfaceContext CreateSurfaceContext(ModuleSurface surface, IDesktopSurface factory)
    {
        var trusted = IsBundledSurface(factory);
        var profiles = trusted ? CreateLiveProfileExchange() : null;
        return BuildSurfaceContext(surface, trusted, profiles);
    }

    private readonly Dictionary<SurfaceExchangeRequest, (Task<SurfaceExchangeResult> Read, CancellationTokenSource Lifetime)> _tabReads = [];

    internal void ResetTabReads()
    {
        foreach (var (_, lifetime) in _tabReads.Values)
        {
            lifetime.Cancel();
            lifetime.Dispose();
        }
        _tabReads.Clear();
    }

    internal async Task PrepareTabReadAsync(string surfaceId, string itemId)
    {
        if (Companion(surfaceId) is not IDesktopGameTab tab || !IsBundledSurface(tab)
            || tab.InitialReadAction is not { Length: > 0 } action
            || _shell.Session.Api is not ISurfaceExchangeApi api) return;
        var request = new SurfaceExchangeRequest(surfaceId, action, itemId);
        if (_tabReads.ContainsKey(request)) return;
        var lifetime = new CancellationTokenSource();
        // The read-only endpoint rejects effectful actions before invoking the provider.
        // Observe faults even if the user never opens the tab.
        var read = api.ExchangeSurfaceAsync(request, lifetime.Token);
        _tabReads.Add(request, (read, lifetime));
        await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task<SurfaceExchangeResult> ReadTabAsync(ISurfaceExchangeApi api, SurfaceExchangeRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_tabReads.Remove(request, out var prepared))
        {
            using var lifetime = prepared.Lifetime;
            if (!prepared.Read.IsCanceled && !prepared.Read.IsFaulted)
            {
                using var registration = ct.Register(lifetime.Cancel);
                return await prepared.Read.WaitAsync(ct).ConfigureAwait(false);
            }
        }
        return await api.ExchangeSurfaceAsync(request, ct).ConfigureAwait(false);
    }

    internal DesktopSurfaceContext CreateGameTabContext(ModuleSurface surface, IDesktopGameTab factory,
        string gameId, string targetId)
    {
        var trusted = IsBundledSurface(factory);
        return BuildSurfaceContext(surface, trusted, profiles: null) with
        {
            RefreshAsync = () => Task.WhenAll(_shell.Library.RefreshGamesAsync(), RefreshCurrentRouteAsync()),
            ExchangeAsync = (request, ct) =>
            {
                if (!IsGameActive || Workspace.GameId != gameId || Workspace.SelectedTargetId != targetId
                    || !surface.Sections.Any(section => section.Items.Any(item =>
                        item.GameId == gameId && item.TargetId == targetId && item.Id == request.ItemId)))
                    throw new OperationCanceledException("The selected instance changed.", ct);
                if (trusted && request.SurfaceId == surface.Id && request.Action == factory.InitialReadAction
                    && _shell.Session.Api is ISurfaceExchangeApi reader)
                    return ReadTabAsync(reader, request, ct);
                return RunSurfaceExchangeAsync(surface.Id, request, ct, trusted && !_detailedReview);
            },
        };
    }

    private DesktopSurfaceContext BuildSurfaceContext(
        ModuleSurface surface,
        bool trusted,
        IDesktopProfileExchange? profiles) =>
        new(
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
            RefreshAsync = RefreshCurrentRouteAsync,
            RequestRemove = itemId => RequestSurfaceRemove(surface.Id, itemId),
            RequestForm = itemId => OpenSurfaceForm(surface.Id, itemId),
            ExchangeAsync = (request, ct) => RunSurfaceExchangeAsync(surface.Id, request, ct),
            OpenGame = itemId => OpenGameFromSnapshot(surface, itemId, targetId: null),
            OpenGameAtTarget = (itemId, targetId) => OpenGameFromSnapshot(surface, itemId, targetId),
            OpenModules = () => _gate.Post(() => Navigate(new ModulesRoute())),
            OpenLibrary = () => _gate.Post(OpenLibraryManagement),
            Profiles = trusted ? profiles : null,
            ReviewHost = trusted ? _reviewHost : null,
        };

    private bool IsBundledSurface(IDesktopSurface factory)
    {
        foreach (var bundled in _desktopSurfaces)
        {
            if (ReferenceEquals(bundled, factory))
                return true;
        }
        return false;
    }

    private IDesktopProfileExchange? CreateLiveProfileExchange()
    {
        if (_disposed)
            return null;
        foreach (var surface in _desktopSurfaces)
        {
            if (surface is not IDesktopProfileExchangeFactory factory)
                continue;
            var live = SurfaceRouting.FindScreen(_shell.Library.Surfaces, surface.SurfaceId);
            if (live is null)
                continue;
            try
            {
                if (!surface.CanRender(live))
                    continue;
                return factory.CreateProfileExchange(BuildSurfaceContext(live, trusted: true, profiles: null));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                _shell.ShowError(exception);
                return null;
            }
        }
        return null;
    }

    private void ReconcileDeferredNativeSurface()
    {
        if (!_nativeSurfaceSyncDeferred || HasLiveModalReview || _disposed)
            return;
        _nativeSurfaceSyncDeferred = false;
        _gate.Post(() =>
        {
            if (_disposed)
                return;
            if (HasLiveModalReview)
            {
                _nativeSurfaceSyncDeferred = true;
                return;
            }
            RefreshNow();
        });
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
        if (HasLiveModalReview)
        {
            _nativeSurfaceSyncDeferred = true;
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

    /// <summary>Selected glyph style token; writes normalize, notify and persist.</summary>
    public string SelectedGlyphStyle
    {
        get => _selectedGlyphStyle;
        set
        {
            var normalized = ShellAppearance.NormalizeGlyphStyle(value);
            if (!SetProperty(ref _selectedGlyphStyle, normalized))
                return;
            _ = EnqueuePreferenceUpdateAsync(current => current with { SelectedGlyphStyle = normalized });
        }
    }

    /// <summary>Whether glyph transitions animate; writes notify and persist.</summary>
    public bool AnimateGlyphs
    {
        get => _animateGlyphs;
        set
        {
            if (!SetProperty(ref _animateGlyphs, value))
                return;
            _ = EnqueuePreferenceUpdateAsync(current => current with { AnimateGlyphs = value });
        }
    }

    /// <summary>Selected accent token; writes normalize, notify and persist.</summary>
    public string SelectedAccent
    {
        get => _selectedAccent;
        set
        {
            var normalized = ShellAppearance.NormalizeAccent(value);
            if (!SetProperty(ref _selectedAccent, normalized))
                return;
            _ = EnqueuePreferenceUpdateAsync(current => current with { SelectedAccent = normalized });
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
        if (_gate.CheckAccess && _refreshing == 0)
            RefreshPending(Pending.Shell);
        else
            QueueRefresh(Pending.Shell);
    }

    // A single navigation raises route, selection and feed events on the calling thread.
    // Project the final state, not every intermediate combination. Commands can drain these
    // flags synchronously; the posted callback then only handles later arrivals.
    private void QueueRefresh(Pending changes)
    {
        if (_disposed) return;
        Interlocked.Or(ref _pending, (int)changes);
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 0)
            _gate.Enqueue(DrainRefresh);
    }

    private void DrainRefresh()
    {
        Interlocked.Exchange(ref _refreshQueued, 0);
        if (Volatile.Read(ref _pending) != 0)
            RefreshPending(0);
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

    // History can be the restored startup page, before any catalog-backed route has opened.
    internal void LoadActivityGames()
    {
        if (!IsDaemonUnavailable && _shell.Library is { HasLoaded: false, IsLoading: false, Error: null }
            && OperationDock.Items.Any(item => item.GameId is not null))
            _ = _shell.Library.EnsureLoadedAsync();
    }

    internal string? PendingInstanceGame { get; set; }

    private void AddFirstInstance(string gameId)
    {
        PendingInstanceGame = gameId;
        OpenGame(gameId);
    }

    /// <summary>Opens a game workspace route through Core overview selection.</summary>
    public void OpenGame(string gameId)
    {
        _shell.Overview.OpenGame(gameId);
        ScheduleRefresh();
    }

    private void OpenGameFromSnapshot(ModuleSurface surface, string itemId, string? targetId)
    {
        if (_disposed)
            return;
        if (!_gate.CheckAccess)
        {
            _gate.Post(() => OpenGameFromSnapshot(surface, itemId, targetId));
            return;
        }
        if (!TryResolveGameItem(surface, itemId, out var gameId))
        {
            _shell.ShowError(new ApiError(
                ApiErrorCodes.NotFound,
                "The selected game item is no longer available; refresh and try again."));
            ScheduleRefresh();
            return;
        }
        var target = string.IsNullOrWhiteSpace(targetId) ? null : targetId.Trim();
        if (target is null)
        {
            OpenGame(gameId);
            return;
        }
        var sameGame = string.Equals(_shell.GameWorkspace.GameId, gameId, StringComparison.Ordinal);
        if (sameGame)
        {
            if (!_shell.GameWorkspace.HasLoadedTargets
                || Workspace.Targets.Any(row => string.Equals(row.Id, target, StringComparison.Ordinal)))
            {
                Workspace.SelectTarget(target);
            }
            OpenGame(gameId);
            return;
        }
        _shell.GameWorkspace.PreselectTarget(target);
        OpenGame(gameId);
    }

    private static bool TryResolveGameItem(ModuleSurface surface, string itemId, out string gameId)
    {
        gameId = string.Empty;
        if (string.IsNullOrWhiteSpace(itemId))
            return false;
        SurfaceItem? match = null;
        var matches = 0;
        foreach (var section in surface.Sections ?? [])
        {
            if (section?.Items is null)
                continue;
            foreach (var item in section.Items)
            {
                if (item is null || !string.Equals(item.Id, itemId, StringComparison.Ordinal))
                    continue;
                match = item;
                matches++;
            }
        }
        if (matches != 1 || string.IsNullOrWhiteSpace(match?.GameId))
            return false;
        gameId = match.GameId;
        return true;
    }

    private sealed class ReviewHost(ShellWindowViewModel owner) : IDesktopReviewHost
    {
        public Task<bool> ShowReviewAsync(Control content, Task<bool> decision, CancellationToken ct = default) =>
            owner.ShowReviewCoreAsync(content, decision, ct);
    }

    private async Task<bool> ShowReviewCoreAsync(Control content, Task<bool> decision, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(decision);
        if (!_gate.CheckAccess)
            return await OnUiThreadAsync(() => ShowReviewCoreAsync(content, decision, ct)).ConfigureAwait(false);
        if (_disposed)
            return false;
        try
        {
            await _reviewGate.WaitAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        try
        {
            if (_disposed)
                return false;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _reviewCancellation = cancellation;
            ReviewContent = content;
            HasReview = true;
            var accepted = false;
            try
            {
                var canceled = Task.Delay(Timeout.InfiniteTimeSpan, cancellation.Token);
                var finished = await Task.WhenAny(decision, canceled).ConfigureAwait(true);
                if (ReferenceEquals(finished, decision) && decision.Status == TaskStatus.RanToCompletion)
                    accepted = decision.Result;
            }
            finally
            {
                if (ReferenceEquals(_reviewCancellation, cancellation))
                    _reviewCancellation = null;
                try
                {
                    cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
                ClearReviewCore();
                ReconcileDeferredNativeSurface();
            }
            return accepted;
        }
        finally
        {
            try
            {
                _reviewGate.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void ClearReviewCore()
    {
        if (_reviewContent is null && !_hasReview)
            return;
        ReviewContent = null;
        HasReview = false;
    }

    private async Task<SurfaceExchangeResult> RunSurfaceExchangeAsync(
        string surfaceId,
        SurfaceExchangeRequest request,
        CancellationToken ct,
        bool directGameAction = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (_disposed)
            throw new OperationCanceledException("The window closed before the action was reviewed.", ct);
        if (!string.Equals(request.SurfaceId, surfaceId, StringComparison.Ordinal))
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ArgumentInvalid,
                "The exchange request does not belong to this surface."));
        }
        if (_shell.Session.Api is not ISurfaceExchangeApi api)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.CapabilityUnavailable,
                "Surface exchange is unavailable in this session."));
        }
        var plan = await api.PlanSurfaceExchangeAsync(request, ct).ConfigureAwait(false);
        if (plan.RequiredGrants is not { Count: > 0 })
            return await api.ExchangeSurfaceAsync(request, ct).ConfigureAwait(false);
        if (!plan.CanApply)
        {
            var diagnostic = plan.Diagnostics?.FirstOrDefault(item => item.Severity == ApiSeverity.Error);
            throw new ApiException(new ApiError(
                ApiErrorCodes.PlanNotApplicable,
                diagnostic?.Message ?? "The host cannot apply this exchange plan right now.",
                Diagnostics: plan.Diagnostics));
        }
        if (directGameAction && SimpleConsentPolicy.CanApplyDirectly(plan,
                [EffectKind.Write, EffectKind.Network], requiresPlanHashAcknowledgement: false))
        {
            var grant = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
            return await api.SubmitSurfaceExchangeAsync(request, grant, ct).ConfigureAwait(false);
        }
        return await OnUiThreadAsync(() => PresentExchangeConsentAsync(api, request, plan, ct)).ConfigureAwait(false);
    }

    private async Task<SurfaceExchangeResult> PresentExchangeConsentAsync(
        ISurfaceExchangeApi api,
        SurfaceExchangeRequest request,
        EffectPlanView plan,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_disposed)
            throw new OperationCanceledException("The window closed before the action was reviewed.", ct);
        if (_consentDialog is not null || HasPromptDialog)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentRequired,
                "Another review is already open. Finish or cancel it before applying this exchange."));
        }
        var action = new SurfaceExchangeActionViewModel(api, request, plan, ct);
        var dialog = ConsentDialogViewModel.ForSurfaceExchange(action, _gate, CreateError);
        dialog.UseSimpleConfirmation(
            "Allow",
            "A feature on this page wants permission to continue. Allow it to make this change?");
        var completion = new TaskCompletionSource<SurfaceExchangeResult?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = default;
        void OnActionChanged()
        {
            if (!ct.IsCancellationRequested)
                return;
            ScheduleCloseExchangeDialog(dialog);
        }
        void OnClosed()
        {
            action.Changed -= OnActionChanged;
            registration.Dispose();
            _exchangeConsentActive = false;
            if (ReferenceEquals(_exchangeCompletion, completion))
                _exchangeCompletion = null;
            if (action.Result is { } result)
                completion.TrySetResult(result);
            else if (action.Refusal is { } refusal)
                completion.TrySetException(refusal);
            else if (action.Failure is { } failure)
            {
                completion.TrySetException(new ApiException(new ApiError(
                    failure.Code,
                    failure.Message,
                    failure.Details)));
            }
            else if (ct.IsCancellationRequested)
                completion.TrySetCanceled(ct);
            else
                completion.TrySetCanceled();
            ReconcileDeferredNativeSurface();
        }
        action.Changed += OnActionChanged;
        dialog.Closed += OnClosed;
        _exchangeConsentActive = true;
        _exchangeCompletion = completion;
        registration = ct.Register(() =>
        {
            _gate.Post(() =>
            {
                if (!ct.IsCancellationRequested)
                    return;
                ScheduleCloseExchangeDialog(dialog);
                completion.TrySetCanceled(ct);
            });
        });
        ShowConsentDialog(dialog);
        if (!ReferenceEquals(_consentDialog, dialog))
        {
            action.Changed -= OnActionChanged;
            dialog.Closed -= OnClosed;
            registration.Dispose();
            _exchangeConsentActive = false;
            if (ReferenceEquals(_exchangeCompletion, completion))
                _exchangeCompletion = null;
            dialog.Dispose();
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentRequired,
                "Another review is already open. Finish or cancel it before applying this exchange."));
        }
        var result = await completion.Task.ConfigureAwait(true);
        return result ?? throw new OperationCanceledException();
    }

    private void ScheduleCloseExchangeDialog(ConsentDialogViewModel dialog)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_consentDialog, dialog) && dialog.CanClose)
                dialog.Close();
        }, DispatcherPriority.Background);
    }

    private Task<T> OnUiThreadAsync<T>(Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_gate.CheckAccess)
            return action();
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_gate.IsDisposed || _disposed)
        {
            completion.TrySetCanceled();
            return completion.Task;
        }
        _gate.Post(() =>
        {
            try
            {
                var task = action();
                _ = ForwardAsync(task, completion);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                completion.TrySetException(exception);
            }
        });
        return completion.Task;

        static async Task ForwardAsync(Task<T> task, TaskCompletionSource<T> completion)
        {
            try
            {
                completion.TrySetResult(await task.ConfigureAwait(false));
            }
            catch (OperationCanceledException exception)
            {
                completion.TrySetCanceled(exception.CancellationToken);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                completion.TrySetException(exception);
            }
        }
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

    private async Task AddLocalGameAsync(string name, string path, string? runner)
    {
        await LocalGameAdder.AddAsync(_shell.Session.Api, name, path, runner, CancellationToken.None);
        if (_disposed) return;
        await RefreshSurfaceAfterMutationAsync();
        if (!_disposed && IsDiscoverActive) ShowAllGames();
    }

    private void ShowAllGames()
    {
        ((ILibraryCatalog)Library).ShowLibrary(string.Empty);
        OpenLibraryManagement();
    }

    internal string MissingRequirements(ModuleOffer offer) =>
        string.Join(", ", _shell.Library.Catalog?.MissingRequirements(offer) ?? []);

    internal void InstallIntegration(ModuleOffer offer)
    {
        if (IsGameActive && Workspace.Integrations.Contains(offer) && (!offer.Installed || offer.UpdateAvailable))
            InstallOffer(offer);
    }

    private void InstallOffer(ModuleOffer offer) => ShowLibraryInstall(
        new LibraryInstallRequest("offer:" + offer.Id, offer.Id, null, offer, false));

    private void ShowLibraryInstall(LibraryInstallRequest request) =>
        ShowPackage(new ModuleInstallRequest(request.ModuleId, request.Version), request.DisplayName, request);

    private void ChangePackage(ModuleInstallRequest request, string name) => ShowPackage(request, name, null);

    private void ShowPackage(ModuleInstallRequest request, string name, LibraryInstallRequest? library)
    {
        if (_disposed || ConsentDialog is not null) return;
        var action = library is null ? _shell.ModuleActions.CreateInstall(request) : _shell.CreateLibraryInstall(library);
        var (verb, description) = request.Action switch
        {
            ModulePackageAction.Remove => ("Remove", $"Remove {name} {request.Version} from this profile? Games and saves are kept."),
            ModulePackageAction.Disable => ("Disable", $"Stop using {name} without removing its files."),
            ModulePackageAction.Enable => ("Enable", $"Start {name} {request.Version} in this profile."),
            ModulePackageAction.Rollback => ("Roll back", $"Restore the saved copy of {name} {request.Version}? This changes the module, not your game data."),
            ModulePackageAction.SwitchVersion => ("Switch version", $"Replace the installed version of {name} with {request.Version} and install its requirements?"),
            _ => (library!.Offer.UpdateAvailable ? "Update" : library.Offer.Installed ? "Enable" : "Install",
                $"Download the signed module {name} {request.Version} and its required modules.")
        };
        var dialog = ConsentDialogViewModel.ForPlanned(action, _gate, CreateError,
            title: $"{verb} {name}", description: description);
        if (request.Action is ModulePackageAction.Remove or ModulePackageAction.Rollback or ModulePackageAction.SwitchVersion)
            dialog.UseSimpleConfirmation(verb, description);
        else
        {
            dialog.UseDirectAction(verb, EffectKind.Write, EffectKind.Network, EffectKind.Execute);
            dialog.SetSimpleConfirmationMessage($"{verb} {name}? {description}");
        }
        var fromDiscover = IsDiscoverActive;
        dialog.OperationStarted += session => _ = ObserveInstallAsync(session, name, fromDiscover);
        ShowConsentDialog(dialog);
    }

    private async Task ObserveInstallAsync(OperationSession session, string name, bool fromDiscover)
    {
        try
        {
            await session.WaitForTerminalAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }
        if (_disposed) return;
        _gate.Post(() =>
        {
            if (_disposed || session.TypedOutcome is not OperationOutcome<ModuleInstallOutcome>
                { Value: { } result }) return;
            Modules.InstallStatus = result switch
            {
                { RestartRequired: true } => $"Restart Rook to finish changing {name}.",
                { Action: ModulePackageAction.Remove } => $"Removed · {name}",
                { Action: ModulePackageAction.Disable } => $"Disabled · {name}",
                { Activated: true } => $"Ready · {name} {result.Version}",
                { Action: ModulePackageAction.Rollback, Activated: false } => $"Restored · {name} {result.Version} · Not active",
                _ => $"{name} isn’t active. Choose Enable in Installed to retry."
            };
            // Catalog invalidation drops the detail before the terminal event arrives.
            // The selection survives until explicitly closed, even if its lookup now fails.
            if (result.Action == ModulePackageAction.Remove && _shell.Modules.SelectedModuleId == result.ModuleId)
                _shell.Modules.ClearSelection();
            if (fromDiscover && IsDiscoverActive && result.Activated)
                ShowAllGames();
            else if (IsModulesActive)
                _ = Modules.RefreshCommand.ExecuteAsync();
            else if (IsDiscoverActive)
            {
                if (!result.Activated) { Navigate(new ModulesRoute()); Modules.ShowRegistryTabCommand.Execute(null); }
                else _ = Discover.RefreshCommand.ExecuteAsync();
            }
        });
    }

    internal void RequestSurfaceInstall(string surfaceId, string itemId) =>
        RequestSurfacePackage(surfaceId, itemId, remove: false);

    internal void RequestSurfaceRemove(string surfaceId, string itemId) =>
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
        if (review.IsRemove)
        {
            var origin = string.IsNullOrWhiteSpace(review.Target)
                ? string.Empty
                : $" from {review.Target}";
            dialog.UseSimpleConfirmation(
                "Remove",
                $"Remove {review.ItemTitle}{origin}? This deletes the installed files.");
        }
        else
        {
            var verb = review.IsUpdate ? "Update" : "Install";
            var destination = string.IsNullOrWhiteSpace(review.Target)
                ? string.Empty
                : $" for {review.Target}";
            dialog.UseDirectAction(
                verb,
                EffectKind.Write,
                EffectKind.Network);
            dialog.SetSimpleConfirmationMessage(
                review.IsUpdate
                    ? $"{verb} {review.ItemTitle}{destination}? Rook will download the newer build and keep your current version."
                    : $"{verb} {review.ItemTitle}{destination}? Rook will download and add it to your library.");
        }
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

    /// <summary>Opens the generic host form or read-only details for one authoritative live item
    /// in the current library snapshot. Missing or ambiguous items show a typed error and trigger
    /// a refresh instead of fabricating data.</summary>
    internal void OpenSurfaceForm(string surfaceId, string itemId)
    {
        if (_disposed)
            return;
        if (!_gate.CheckAccess)
        {
            _gate.Post(() =>
            {
                if (!_disposed)
                    OpenSurfaceForm(surfaceId, itemId);
            });
            return;
        }
        if (ConsentDialog is not null || HasPromptDialog)
            return;
        ModuleSurface? surface = null;
        if (!string.IsNullOrWhiteSpace(surfaceId))
        {
            foreach (var candidate in _shell.Library.Surfaces ?? [])
            {
                if (candidate is not null
                    && SurfaceRouting.IsSupported(candidate)
                    && string.Equals(candidate.Id, surfaceId, StringComparison.Ordinal))
                {
                    surface = candidate;
                    break;
                }
            }
        }
        SurfaceItem? match = null;
        var matches = 0;
        if (surface is not null && !string.IsNullOrWhiteSpace(itemId))
        {
            foreach (var section in surface.Sections ?? [])
            {
                if (section?.Items is null)
                    continue;
                foreach (var candidate in section.Items)
                {
                    if (candidate is null || !string.Equals(candidate.Id, itemId, StringComparison.Ordinal))
                        continue;
                    match = candidate;
                    matches++;
                }
            }
        }
        if (surface is null || matches != 1 || match is null)
        {
            var error = surface is null
                ? new ApiError(
                    SurfaceErrorCodes.SurfaceNotFound,
                    "The surface is no longer available; refresh before opening this item.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["surfaceId"] = surfaceId ?? string.Empty,
                    })
                : new ApiError(
                    ApiErrorCodes.NotFound,
                    matches > 1
                        ? "The item id is ambiguous on this surface; refresh before opening it."
                        : "The item is no longer available; refresh before opening it.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["surfaceId"] = surfaceId ?? string.Empty,
                        ["itemId"] = itemId ?? string.Empty,
                    });
            _shell.ShowError(error);
            ScheduleRefresh();
            return;
        }
        var title = string.IsNullOrWhiteSpace(match.Title) ? itemId : match.Title.Trim();
        var form = new SurfaceFormViewModel(surface.Id, itemId, title, match.Subtitle, match.Form);
        SurfaceForm = null;
        SurfaceForm = form;
    }

    /// <summary>Closes the generic host form or read-only details without cancelling host work.</summary>
    internal void CloseSurfaceForm() => SurfaceForm = null;

    private void OnSurfaceFormCancelled()
    {
        if (_disposed)
            return;
        if (!_gate.CheckAccess)
        {
            _gate.Post(() =>
            {
                if (!_disposed)
                    SurfaceForm = null;
            });
            return;
        }
        SurfaceForm = null;
    }

    private void OnSurfaceFormReviewRequested(SurfaceFormRequest request)
    {
        if (_disposed || request is null)
            return;
        if (!_gate.CheckAccess)
        {
            _gate.Post(() =>
            {
                if (!_disposed)
                    OnSurfaceFormReviewRequested(request);
            });
            return;
        }
        var form = _surfaceForm;
        if (form is null || ConsentDialog is not null || HasPromptDialog)
            return;
        if (!_shell.TryCreateSurfaceForm(form.SurfaceId, form.ItemId, request, out var review, out var error)
            || review is null)
        {
            if (error is not null)
            {
                form.SetError(error);
                if (error.Code is ApiErrorCodes.PlanNotApplicable or ApiErrorCodes.NotFound)
                    _ = RefreshSurfaceAfterMutationAsync();
            }
            return;
        }
        var dialog = ConsentDialogViewModel.ForPlanned(
            review.Action,
            _gate,
            CreateError,
            title: $"Review changes to {review.ItemTitle}",
            description: SurfaceFormConsentText(review));
        dialog.UseDirectAction(
            "Save changes",
            EffectKind.Write,
            EffectKind.Network);
        dialog.SetSimpleConfirmationMessage(
            $"Save these changes to {review.ItemTitle}?\n\n{SurfaceFormConsentText(review)}");
        var closed = false;
        var errorSeen = false;
        void OnActionChanged()
        {
            if (!_gate.CheckAccess)
            {
                _gate.Post(OnActionChanged);
                return;
            }
            if (closed || _disposed)
                return;
            var actionError = review.Action.Error;
            if (actionError is null)
            {
                errorSeen = false;
                if (ReferenceEquals(_surfaceForm, form) && form.HasError)
                    form.ClearError();
                return;
            }
            if (errorSeen)
                return;
            errorSeen = true;
            if (ReferenceEquals(_surfaceForm, form))
                form.SetError(actionError);
            _ = RefreshSurfaceAfterMutationAsync();
        }
        review.Action.Changed += OnActionChanged;
        dialog.Closed += () =>
        {
            closed = true;
            review.Action.Changed -= OnActionChanged;
            if (_disposed || !ReferenceEquals(_surfaceForm, form))
                return;
            if (review.Action.Error is { } lastError)
                form.SetError(lastError);
            ScheduleRefresh();
        };
        dialog.OperationStarted += session =>
        {
            if (_disposed || !ReferenceEquals(_surfaceForm, form))
                return;
            form.SetBusy(true);
            _ = ObserveSurfaceFormTerminalAsync(session, form);
        };
        ShowConsentDialog(dialog);
    }

    private async Task RefreshSurfaceAfterMutationAsync()
    {
        try
        {
            await _shell.Library.RefreshGamesAsync().ConfigureAwait(true);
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

    private static string SurfaceFormConsentText(SurfaceFormReview review)
    {
        if (review.Changes.Count == 0)
            return $"No fields to edit. Confirm this action to {review.Submit}.";
        var builder = new StringBuilder();
        for (var index = 0; index < review.Changes.Count; index++)
        {
            if (index > 0)
                builder.Append('\n');
            var change = review.Changes[index];
            builder.Append(change.Label).Append(": ").Append(change.Value);
        }
        return builder.ToString();
    }

    private async Task ObserveSurfaceFormTerminalAsync(
        OperationSession session,
        SurfaceFormViewModel form)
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
                await _shell.Library.RefreshGamesAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
            {
                await ReportErrorAsync(exception).ConfigureAwait(false);
            }
            _gate.Post(() =>
            {
                if (_disposed)
                    return;
                if (ReferenceEquals(_surfaceForm, form))
                    SurfaceForm = null;
                ScheduleRefresh();
            });
            return;
        }
        _gate.Post(() =>
        {
            if (_disposed)
                return;
            if (ReferenceEquals(_surfaceForm, form))
            {
                form.SetBusy(false);
                if (error is not null)
                    form.SetError(error);
            }
            if (error is not null)
            {
                _shell.ShowError(error);
                ScheduleRefresh();
            }
            else
            {
                ScheduleRefresh();
            }
        });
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
                await _shell.Library.RefreshGamesAsync().ConfigureAwait(false);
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

    /// <summary>Starts one-click play for the workspace default launch command. If no target is
    /// selected, forwards to Core's read-only preview so its typed error is shown.</summary>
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
        await StartGameAsync(command, Workspace.SelectedTarget?.Target,
            () => IsGameActive && command == _shell.GameWorkspace.DefaultLaunchCommand).ConfigureAwait(true);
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
        dialog.UseSimpleConfirmation("Launch", "Start this game now?");
        ShowConsentDialog(dialog);
    }

    /// <summary>Shows a consent dialog and begins its automatic read-only planning when planned.
    /// Only the dialog's own Plan/Apply commands can execute effects after explicit confirmation.
    /// The shell's persisted review mode is applied before planning starts.</summary>
    public void ShowConsentDialog(ConsentDialogViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        if (_disposed)
            return;
        if (_consentDialog is not null)
            return;
        dialog.SetDetailedReview(_detailedReview);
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
        ResetTabReads();
        var reviewCancellation = _reviewCancellation;
        _reviewCancellation = null;
        reviewCancellation?.Cancel();
        reviewCancellation?.Dispose();
        ClearReviewCore();
        _exchangeCompletion?.TrySetCanceled();
        _exchangeCompletion = null;
        _exchangeConsentActive = false;
        DesktopViews.Select(null);
        _shell.PropertyChanged -= OnShellPropertyChanged;
        _shell.Overview.Changed -= OnOverviewChanged;
        _shell.GameWorkspace.Changed -= OnWorkspaceChanged;
        Workspace.ResetCatalog();
        _shell.Library.Changed -= OnLibraryChanged;
        Library.PropertyChanged -= OnLibraryPropertyChanged;
        Presentation.Dispose();
        _shell.Library.InstallRequested -= OnLibraryInstallRequested;
        _shell.Modules.Changed -= OnModulesChanged;
        _shell.Modules.UnsandboxedRequested -= OnModuleUnsandboxedRequested;
        _shell.OperationsList.Changed -= OnOperationsChanged;
        _shell.Settings.Changed -= OnSettingsChanged;
        _shell.Doctor.Changed -= OnDoctorChanged;
        _shell.Doctor.Diagnostics.Changed -= OnDoctorChanged;
        _shell.Navigation.Changed -= OnCoreChanged;
        _shell.Session.Changed -= OnCoreChanged;
        _shell.Session.StateChanged -= OnSessionStateChanged;
        _shell.PromptQueue.Changed -= OnCoreChanged;
        if (_shell.State is { } state)
        {
            state.StatusChanged -= OnStateStatusChanged;
            state.Faulted -= OnStateFaulted;
            state.ResyncAcknowledged -= OnResyncAcknowledged;
            state.ResyncAcknowledgementFailed -= OnResyncAcknowledgementFailed;
            state.WatchError -= OnStateFaulted;
        }
        var consent = _consentDialog;
        _consentDialog = null;
        consent?.Dispose();
        _promptDialog?.Clear();
        _promptDialog = null;
        CloseSurfaceForm();
        DetachNativeSurface(notify: false);
        _reviewGate.Dispose();
        _gate.Dispose();
    }

    /// <summary>Refreshes all App projections from Core state. Runs only on the UI thread.</summary>
    public void RefreshNow() => RefreshPending(Pending.All);

    private void RefreshPending(Pending requested)
    {
        if (_disposed)
            return;
        if (Interlocked.Exchange(ref _refreshing, 1) != 0)
            return;
        try
        {
            RefreshCore(requested | (Pending)Interlocked.Exchange(ref _pending, 0));
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    private void RefreshCore(Pending changes)
    {
        var oldScreens = SurfaceScreens;
        var wasUnavailable = IsDaemonUnavailable;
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
        // Keep the shelf usable until the game has its target-scoped tabs. Re-evaluate
        // the current route on each feed event, so Back or another choice wins.
        Library.IsOpeningGame = previousRoute is LibraryRoute && IsLibraryActive && !IsDaemonUnavailable
            && route is GameRoute or GameContentRoute && _shell.GameWorkspace.IsPreparingNavigation;
        if (Library.IsOpeningGame)
            route = previousRoute!;
        _observedRoute = route;
        if (!Equals(previousRoute, route))
            CloseSurfaceForm();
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
        if (IsGameActive && route is not (GameRoute or GameContentRoute))
            Workspace.ResetCatalog();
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

        if ((changes & Pending.Overview) != 0) Overview.Refresh();
        if ((changes & Pending.Library) != 0)
        {
            Library.Refresh();
            Discover.Refresh();
        }
        var libraryGameId = route switch
        {
            GameRoute game => game.GameId,
            GameContentRoute content => content.GameId,
            _ => null,
        };
        Workspace.LibraryGame = libraryGameId is not null
            && string.Equals(_shell.GameWorkspace.GameId, libraryGameId, StringComparison.Ordinal)
            ? Library.Shortcuts.FirstOrDefault(row =>
                string.Equals(row.NavigationId, libraryGameId, StringComparison.Ordinal))
            : null;
        if (!IsPlayActive && PendingInstanceGame != libraryGameId) PendingInstanceGame = null;
        if ((changes & Pending.Workspace) != 0) Workspace.Refresh();
        if ((changes & (Pending.Workspace | Pending.Library)) != 0)
            Workspace.Integrations = _shell.Library.IntegrationsFor(IsGameActive ? Workspace.Card : null);
        if (!wasPlaying && IsPlayActive)
            Presentation.Refresh();
        var namesChanged = (changes & (Pending.Library | Pending.Workspace)) != 0;
        if (namesChanged)
        {
            Operations.Names.Clear();
            OperationDock.RefreshNames();
        }
        if ((changes & Pending.Operations) != 0 || (namesChanged && IsOperationsActive))
            Operations.Refresh();
        if ((changes & Pending.Modules) != 0 || IsModulesActive && (changes & Pending.Library) != 0)
            Modules.Refresh();
        DesktopViews.Select(IsModulesActive ? _shell.Modules.SelectedModule : null);
        RefreshSidebar();
        if ((changes & Pending.Settings) != 0) Settings.Refresh();
        if ((changes & Pending.Doctor) != 0) Doctor.Refresh();
        OperationDock.Refresh();
        if (IsOperationsActive || OperationDock.IsPresenting) LoadActivityGames();
        Workspace.Basket.SetInstallBusy(OperationDock.Items.Any(item =>
            item.IsLive && item.Kind is "content.apply" or "target.create"));
        _promptDialog?.Update(_shell.PromptQueue.Current);
        HasPromptDialog = _promptDialog?.IsOpen ?? false;
        if (_consentDialog is not null)
            _consentDialog.Refresh();
        if (!Equals(previousRoute, route) || (changes & Pending.Library) != 0)
            OnPropertyChanged(nameof(ParentShelf));
        if (!Equals(previousRoute, route) || !ReferenceEquals(oldScreens, SurfaceScreens)
            || wasUnavailable != IsDaemonUnavailable || (IsGameActive && (changes & Pending.Workspace) != 0))
            LayoutChanged?.Invoke();
    }

    private void OnConsentDialogClosed(ConsentDialogViewModel dialog)
    {
        if (!ReferenceEquals(_consentDialog, dialog))
            return;
        ConsentDialog = null;
        OnPropertyChanged(nameof(ConsentDialog));
        OnPropertyChanged(nameof(HasConsentDialog));
        dialog.Dispose();
        ReconcileDeferredNativeSurface();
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
        _preferences = preferences with { Layout = _layout };
        if (_detailedReview != preferences.DetailedReview)
        {
            _detailedReview = preferences.DetailedReview;
            OnPropertyChanged(nameof(DetailedReview));
            ConsentDialog?.SetDetailedReview(_detailedReview);
        }
        WindowWidth = preferences.WindowWidth;
        WindowHeight = preferences.WindowHeight;
        WindowStateToken = preferences.WindowState;
    }

    private void OnOverviewChanged() => QueueRefresh(Pending.Overview);
    private void OnWorkspaceChanged() => QueueRefresh(Pending.Workspace);
    private void OnLibraryChanged() => QueueRefresh(Pending.Library);
    private void OnModulesChanged() => QueueRefresh(Pending.Modules);
    private void OnOperationsChanged() => QueueRefresh(Pending.Operations);
    private void OnSettingsChanged() => QueueRefresh(Pending.Settings);
    private void OnDoctorChanged() => QueueRefresh(Pending.Doctor);
    private void OnCoreChanged() => QueueRefresh(Pending.Shell);

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Navigation, session and library already have dedicated subscriptions.
        if (e.PropertyName is nameof(ShellViewModel.ErrorBanner) or null or "")
            OnCoreChanged();
    }

    private void OnSessionStateChanged(DaemonConnectionState state)
    {
        if (state is DaemonConnectionState.Ready or DaemonConnectionState.Draining)
            Interlocked.Increment(ref _connectionTransitionSequence);
        OnCoreChanged();
    }

    private void OnStateStatusChanged(StateWatchStatus status) => OnCoreChanged();

    private void OnStateFaulted(ApiError error) => OnCoreChanged();

    private void OnResyncAcknowledged(AcknowledgeResyncReply reply) => OnCoreChanged();

    private void OnResyncAcknowledgementFailed(ApiError error) => OnCoreChanged();
}
