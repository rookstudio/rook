using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.GameWorkspace;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Overview;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Navigation;

/// <summary>Toolkit-neutral shell composition: connection status, navigation, overview, selected
/// game workspace, operation dock (including the global prompt queue), consent coordinator,
/// diagnostics and error banner. The operation dock and prompt queue live at shell level and never
/// depend on the current route.</summary>
public sealed class ShellViewModel : ObservableObject, IDisposable
{
    private readonly PlanConsentCoordinator _consent;
    private readonly ApplicationStateCoordinator? _state;
    private readonly object _gate = new();
    private PresentedError? _errorBanner;
    private Task _lastOverviewActivation = Task.CompletedTask;
    private Task _lastGameActivation = Task.CompletedTask;
    private Task _lastModulesActivation = Task.CompletedTask;
    private bool _disposed;

    /// <summary>Composes the shell over already-created coordinators and the shared operation board.</summary>
    public ShellViewModel(
        DaemonSessionCoordinator session,
        OperationBoard operations,
        NavigationCoordinator navigation,
        PlanConsentCoordinator consent,
        ApplicationStateCoordinator? state = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(consent);
        Session = session;
        Operations = operations;
        Navigation = navigation;
        _consent = consent;
        _state = state;
        Diagnostics = new DiagnosticsViewModel();
        Overview = new OverviewViewModel(session.Api, state, navigation);
        GameWorkspace = new GameWorkspaceViewModel(session.Api, state);
        Modules = new ModulesViewModel(session.Api, state);
        Overview.Changed += OnOverviewChanged;
        GameWorkspace.Changed += OnGameWorkspaceChanged;
        session.Changed += OnSessionChanged;
        navigation.Changed += OnNavigationChanged;
        navigation.DiagnosticRaised += OnNavigationDiagnostic;
        ActivateCurrentRoute();
    }

    /// <summary>Daemon session coordinator.</summary>
    public DaemonSessionCoordinator Session { get; }

    /// <summary>Operation board and dock state.</summary>
    public OperationBoard Operations { get; }

    /// <summary>Global prompt queue, independent of the current route.</summary>
    public PromptQueueViewModel PromptQueue => Operations.PromptQueue;

    /// <summary>Semantic navigation coordinator.</summary>
    public NavigationCoordinator Navigation { get; }

    /// <summary>Plan/consent coordinator.</summary>
    public PlanConsentCoordinator Consent => _consent;

    /// <summary>Shared state coordinator when composed.</summary>
    public ApplicationStateCoordinator? State => _state;

    /// <summary>Grouped diagnostics surface.</summary>
    public DiagnosticsViewModel Diagnostics { get; }

    /// <summary>Read-only overview of games, accounts, health and diagnostics.</summary>
    public OverviewViewModel Overview { get; }

    /// <summary>Read-only workspace for the game selected by the current route.</summary>
    public GameWorkspaceViewModel GameWorkspace { get; }

    /// <summary>Read-only installed modules, selected detail and registry surface.</summary>
    public ModulesViewModel Modules { get; }

    /// <summary>Current semantic route.</summary>
    public ShellRoute CurrentRoute => Navigation.CurrentRoute;

    /// <summary>Whether the overview surface is the current route.</summary>
    public bool IsOverviewRouteActive => CurrentRoute is OverviewRoute;

    /// <summary>Whether a game workspace route is current.</summary>
    public bool IsGameRouteActive => CurrentRoute is GameRoute;

    /// <summary>Whether the modules surface is the current route.</summary>
    public bool IsModulesRouteActive => CurrentRoute is ModulesRoute;

    /// <summary>Latest background load started when the overview route became active.</summary>
    public Task LastOverviewActivation
    {
        get { lock (_gate) return _lastOverviewActivation; }
    }

    /// <summary>Latest background load started when a game route became active.</summary>
    public Task LastGameActivation
    {
        get { lock (_gate) return _lastGameActivation; }
    }

    /// <summary>Latest background load started when the modules route became active.</summary>
    public Task LastModulesActivation
    {
        get { lock (_gate) return _lastModulesActivation; }
    }

    /// <summary>Current explicit daemon connection state.</summary>
    public DaemonConnectionState ConnectionState => Session.State;

    /// <summary>Presented error for the current connection state, when not ready.</summary>
    public PresentedError? ConnectionError => Session.Error;

    /// <summary>Current error banner, set explicitly or by navigation diagnostics.</summary>
    public PresentedError? ErrorBanner
    {
        get { lock (_gate) return _errorBanner; }
    }

    /// <summary>Shows a presented error in the shell banner.</summary>
    public void ShowError(PresentedError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        lock (_gate)
            _errorBanner = error;
        OnPropertyChanged(nameof(ErrorBanner));
    }

    /// <summary>Presents and shows an API exception.</summary>
    public void ShowError(ApiException exception) => ShowError(ErrorPresenter.Present(exception));

    /// <summary>Presents and shows an API error.</summary>
    public void ShowError(ApiError error) => ShowError(ErrorPresenter.Present(error));

    /// <summary>Presents and shows any exception.</summary>
    public void ShowError(Exception exception) => ShowError(ErrorPresenter.Present(exception));

    /// <summary>Clears the error banner.</summary>
    public void DismissError()
    {
        lock (_gate)
            _errorBanner = null;
        OnPropertyChanged(nameof(ErrorBanner));
    }

    /// <summary>Navigates to a semantic route.</summary>
    public void NavigateTo(ShellRoute route) => Navigation.Navigate(route);

    /// <summary>Navigates back if possible.</summary>
    public void Back() => Navigation.Back();

    /// <summary>Navigates forward if possible.</summary>
    public void Forward() => Navigation.Forward();

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        Session.Changed -= OnSessionChanged;
        Navigation.Changed -= OnNavigationChanged;
        Navigation.DiagnosticRaised -= OnNavigationDiagnostic;
        Overview.Changed -= OnOverviewChanged;
        GameWorkspace.Changed -= OnGameWorkspaceChanged;
        Overview.Dispose();
        GameWorkspace.Dispose();
        Modules.Dispose();
    }

    private void ActivateCurrentRoute()
    {
        switch (CurrentRoute)
        {
            case OverviewRoute:
                StartOverviewActivation();
                break;
            case GameRoute game:
                Overview.SelectGame(game.GameId);
                if (!IsCurrentRouteGame(game.GameId))
                    return;
                StartGameActivation(game.GameId);
                break;
            case GameContentRoute content:
                Overview.SelectGame(content.GameId);
                if (!IsCurrentRouteGame(content.GameId))
                    return;
                StartGameActivation(content.GameId);
                break;
            case ModulesRoute:
                StartModulesActivation();
                break;
        }
    }

    private bool IsCurrentRouteGame(string gameId) =>
        TryGetRouteGame(Navigation.CurrentRoute, out var currentGameId)
        && string.Equals(currentGameId, gameId, StringComparison.Ordinal);

    private static bool TryGetRouteGame(ShellRoute route, out string gameId)
    {
        switch (route)
        {
            case GameRoute game:
                gameId = game.GameId;
                return true;
            case GameContentRoute content:
                gameId = content.GameId;
                return true;
            default:
                gameId = string.Empty;
                return false;
        }
    }

    private void OnSessionChanged()
    {
        OnPropertyChanged(nameof(ConnectionState));
        OnPropertyChanged(nameof(ConnectionError));
    }

    private void OnNavigationChanged()
    {
        OnPropertyChanged(nameof(CurrentRoute));
        OnPropertyChanged(nameof(IsOverviewRouteActive));
        OnPropertyChanged(nameof(IsGameRouteActive));
        OnPropertyChanged(nameof(IsModulesRouteActive));
        ActivateCurrentRoute();
    }

    private void OnOverviewChanged()
    {
        if (TryGetRouteGame(Navigation.CurrentRoute, out var gameId)
            && Overview.HasLoaded
            && !Overview.Games.Any(card =>
                string.Equals(card.GameId, gameId, StringComparison.Ordinal)))
        {
            Navigation.ReportGameUnavailable(gameId);
        }
    }

    private void OnGameWorkspaceChanged()
    {
        if (!TryGetRouteGame(Navigation.CurrentRoute, out var gameId)
            || !string.Equals(GameWorkspace.GameId, gameId, StringComparison.Ordinal))
        {
            return;
        }
        if (GameWorkspace.GameError?.Code is ApiErrorCodes.GameNotFound or ApiErrorCodes.NotFound)
        {
            Navigation.ReportGameUnavailable(gameId);
            return;
        }
        if (GameWorkspace.Game is not null)
            Overview.SelectGame(gameId);
    }

    private void StartOverviewActivation()
    {
        var task = ActivateOverviewAsync();
        lock (_gate)
        {
            if (_disposed)
                return;
            _lastOverviewActivation = task;
        }
        _ = task;
    }

    private async Task ActivateOverviewAsync()
    {
        try
        {
            await Overview.EnsureLoadedAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
            }
            ShowError(ErrorPresenter.Present(exception));
        }
    }

    private void StartGameActivation(string gameId)
    {
        if (!IsCurrentRouteGame(gameId))
            return;
        var task = ActivateGameAsync(gameId);
        lock (_gate)
        {
            if (_disposed)
                return;
            _lastGameActivation = task;
        }
        _ = task;
    }

    private async Task ActivateGameAsync(string gameId)
    {
        if (!IsCurrentRouteGame(gameId))
            return;
        try
        {
            await GameWorkspace.SelectGameAsync(gameId).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
            }
            ShowError(ErrorPresenter.Present(exception));
        }
    }

    private void StartModulesActivation()
    {
        var task = ActivateModulesAsync();
        lock (_gate)
        {
            if (_disposed)
                return;
            _lastModulesActivation = task;
        }
        _ = task;
    }

    private async Task ActivateModulesAsync()
    {
        try
        {
            await Modules.EnsureLoadedAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
            }
            ShowError(ErrorPresenter.Present(exception));
        }
    }

    private void OnNavigationDiagnostic(PresentedError error)
    {
        ShowError(error);
        Diagnostics.SetError(error);
        if (error.Code != DesktopErrorCodes.RouteGameMissing)
            return;
        string? gameId = error.Details.TryGetValue("gameId", out var id) ? id : null;
        if (gameId is null || string.Equals(Overview.SelectedGameId, gameId, StringComparison.Ordinal))
            Overview.SelectGame(null);
        if (gameId is null
            || string.Equals(GameWorkspace.GameId, gameId, StringComparison.Ordinal))
        {
            GameWorkspace.ClearSelection();
        }
    }
}
