using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Navigation;

/// <summary>Toolkit-neutral shell composition: connection status, navigation, operation dock
/// (including the global prompt queue), consent coordinator, diagnostics and error banner. The
/// operation dock and prompt queue live at shell level and never depend on the current route.</summary>
public sealed class ShellViewModel : ObservableObject, IDisposable
{
    private readonly PlanConsentCoordinator _consent;
    private readonly ApplicationStateCoordinator? _state;
    private readonly object _gate = new();
    private PresentedError? _errorBanner;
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
        Modules = new ModulesViewModel(session.Api, state);
        session.Changed += OnSessionChanged;
        navigation.Changed += OnNavigationChanged;
        navigation.DiagnosticRaised += OnNavigationDiagnostic;
        if (navigation.CurrentRoute is ModulesRoute)
            StartModulesActivation();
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

    /// <summary>Read-only installed modules, selected detail and registry surface.</summary>
    public ModulesViewModel Modules { get; }

    /// <summary>Current semantic route.</summary>
    public ShellRoute CurrentRoute => Navigation.CurrentRoute;

    /// <summary>Whether the modules surface is the current route.</summary>
    public bool IsModulesRouteActive => CurrentRoute is ModulesRoute;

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
        Modules.Dispose();
    }

    private void OnSessionChanged()
    {
        OnPropertyChanged(nameof(ConnectionState));
        OnPropertyChanged(nameof(ConnectionError));
    }

    private void OnNavigationChanged()
    {
        OnPropertyChanged(nameof(CurrentRoute));
        OnPropertyChanged(nameof(IsModulesRouteActive));
        if (CurrentRoute is ModulesRoute)
            StartModulesActivation();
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
    }
}
