using System.ComponentModel;
using System.Globalization;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Diagnostics;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.GameWorkspace;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Overview;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.Settings;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Navigation;

/// <summary>One validated surface package request bound to the live snapshot. The action owns
/// planning, shared consent and operation tracking; the remaining values are the exact display
/// identity the person reviews before applying.</summary>
public sealed record SurfacePackageReview(
    PlannedActionViewModel<EffectPlanView, bool> Action,
    string ItemTitle,
    string Target,
    bool IsUpdate,
    bool IsRemove);

/// <summary>One editable form field as shown in the reviewed change summary. The label and
/// canonical value are display-only and never persisted or logged.</summary>
public sealed record SurfaceFormFieldReview(string Name, string Label, string Value);

/// <summary>One validated surface form request bound to the live item revision. The action owns
/// read-only planning, shared consent and operation tracking; the changes summarise the exact
/// canonical values the person is asked to confirm.</summary>
public sealed record SurfaceFormReview(
    PlannedActionViewModel<EffectPlanView, bool> Action,
    string ItemTitle,
    string Revision,
    string Submit,
    IReadOnlyList<SurfaceFormFieldReview> Changes);

/// <summary>Toolkit-neutral shell composition: connection status, navigation, overview, selected
/// game workspace, library, operation dock (including the global prompt queue), consent
/// coordinator, diagnostics and error banner. The operation dock and prompt queue live at shell
/// level and never depend on the current route.</summary>
public sealed class ShellViewModel : ObservableObject, IDisposable
{
    private readonly PlanConsentCoordinator _consent;
    private readonly ApplicationStateCoordinator? _state;
    private readonly HostActiveTriggerSource _libraryTriggerSource;
    private readonly object _gate = new();
    private PresentedError? _errorBanner;
    private Task _lastOverviewActivation = Task.CompletedTask;
    private Task _lastGameActivation = Task.CompletedTask;
    private Task _lastLibraryActivation = Task.CompletedTask;
    private Task _lastDiscoverActivation = Task.CompletedTask;
    private Task _lastSurfaceActivation = Task.CompletedTask;
    private Task _lastModulesActivation = Task.CompletedTask;
    private Task _lastOperationsActivation = Task.CompletedTask;
    private Task _lastSettingsActivation = Task.CompletedTask;
    private Task _lastDiagnosticsActivation = Task.CompletedTask;
    private Task _lastRouteRefresh = Task.CompletedTask;
    private ShellRoute? _routeWorkRoute;
    private Task? _routeWork;
    private DaemonConnectionState _observedSessionState;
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
        _libraryTriggerSource = new HostActiveTriggerSource(session.Api);
        Library = new LibraryViewModel(session.Api, state, _libraryTriggerSource);
        Library.PropertyChanged += OnLibraryPropertyChanged;
        Modules = new ModulesViewModel(session.Api, state);
        OperationsList = new OperationsViewModel(session.Api, operations, state);
        Settings = new SettingsViewModel(session.Api, state);
        GameActions = new GameActionsViewModel(session.Api, _consent, operations);
        ContentActions = new ContentActionsViewModel(session.Api, _consent, operations);
        ModuleActions = new ModuleActionsViewModel(session.Api, _consent, operations);
        AccountActions = new AccountActionsViewModel(session.Api, operations);
        SettingsActions = new SettingsActionsViewModel(session.Api, operations);
        Doctor = new DoctorViewModel(session.Api);
        Overview.Changed += OnOverviewChanged;
        GameWorkspace.Changed += OnGameWorkspaceChanged;
        session.Changed += OnSessionChanged;
        _observedSessionState = session.State;
        session.StateChanged += OnSessionStateChanged;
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

    /// <summary>Read-only installed and available game library aggregate with deterministic search
    /// and advisory host-trigger suggestions. The single Library route surfaces the installed
    /// partition; the shell's independent Play presentation shares the same data, selection and
    /// row-opening path; the Discover route surfaces available signed registry offers from the
    /// same snapshot.</summary>
    public LibraryViewModel Library { get; }

    /// <summary>Discover projection over the same signed registry read model as
    /// <see cref="Library"/>.</summary>
    public LibraryViewModel Discover => Library;

    /// <summary>Read-only installed modules, selected detail and registry surface.</summary>
    public ModulesViewModel Modules { get; }

    /// <summary>Paged retained operations and live board session/prompt surface.</summary>
    public OperationsViewModel OperationsList { get; }

    /// <summary>Read-only effective settings snapshot and local identity surface.</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>Typed effectful game actions: launch, target selection/create/delete and checkpoints.</summary>
    public GameActionsViewModel GameActions { get; }

    /// <summary>Typed effectful content actions: apply, edits, deployment, packs and updates.</summary>
    public ContentActionsViewModel ContentActions { get; }

    /// <summary>Typed effectful module actions: plan-first signed-registry install.</summary>
    public ModuleActionsViewModel ModuleActions { get; }

    /// <summary>Typed effectful account actions: bind, sign-in, refresh and removal.</summary>
    public AccountActionsViewModel AccountActions { get; }

    /// <summary>Typed effectful settings and local identity actions.</summary>
    public SettingsActionsViewModel SettingsActions { get; }

    /// <summary>Read-only doctor refresh surface with typed grouped diagnostics.</summary>
    public DoctorViewModel Doctor { get; }

    /// <summary>Current semantic route.</summary>
    public ShellRoute CurrentRoute => Navigation.CurrentRoute;

    /// <summary>Whether the overview surface is the current route.</summary>
    public bool IsOverviewRouteActive => CurrentRoute is OverviewRoute;

    /// <summary>Whether a game workspace route is current.</summary>
    public bool IsGameRouteActive => CurrentRoute is GameRoute;

    /// <summary>Whether the modules surface is the current route.</summary>
    public bool IsModulesRouteActive => CurrentRoute is ModulesRoute;

    /// <summary>Whether the library surface is the current route.</summary>
    public bool IsLibraryRouteActive => CurrentRoute is LibraryRoute;

    /// <summary>Whether a module-supplied surface screen is the current route.</summary>
    public bool IsSurfaceRouteActive => CurrentRoute is SurfaceRoute;

    /// <summary>Navigable version 1 ordinary module surfaces in host order.</summary>
    public IReadOnlyList<ModuleSurface> SurfaceScreens => SurfaceRouting.Screens(Library.Surfaces);

    /// <summary>The authoritative module-supplied Library/Play catalog surface, when present.</summary>
    public ModuleSurface? CatalogSurface => SurfaceRouting.Catalog(Library.Surfaces);

    /// <summary>The active ordinary surface screen for the current route, or null.</summary>
    public ModuleSurface? ActiveSurface => CurrentRoute is SurfaceRoute surface
        ? SurfaceRouting.FindScreen(Library.Surfaces, surface.SurfaceId)
        : null;

    /// <summary>Whether the discover surface is the current route.</summary>
    public bool IsDiscoverRouteActive => CurrentRoute is DiscoverRoute;

    /// <summary>Whether the operations surface is the current route.</summary>
    public bool IsOperationsRouteActive => CurrentRoute is OperationsRoute;

    /// <summary>Whether the settings surface is the current route.</summary>
    public bool IsSettingsRouteActive => CurrentRoute is SettingsRoute;

    /// <summary>Whether the diagnostics surface is the current route.</summary>
    public bool IsDiagnosticsRouteActive => CurrentRoute is DiagnosticsRoute;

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

    /// <summary>Latest background load started when the library route became active.</summary>
    public Task LastLibraryActivation
    {
        get { lock (_gate) return _lastLibraryActivation; }
    }

    /// <summary>Latest background load started when the discover route became active.</summary>
    public Task LastDiscoverActivation
    {
        get { lock (_gate) return _lastDiscoverActivation; }
    }

    /// <summary>Latest background load started when a module surface screen became active.</summary>
    public Task LastSurfaceActivation
    {
        get { lock (_gate) return _lastSurfaceActivation; }
    }

    /// <summary>Latest background load started when the operations route became active.</summary>
    public Task LastOperationsActivation
    {
        get { lock (_gate) return _lastOperationsActivation; }
    }

    /// <summary>Latest background load started when the settings route became active.</summary>
    public Task LastSettingsActivation
    {
        get { lock (_gate) return _lastSettingsActivation; }
    }

    /// <summary>Latest background refresh started when the diagnostics route became active.</summary>
    public Task LastDiagnosticsActivation
    {
        get { lock (_gate) return _lastDiagnosticsActivation; }
    }

    /// <summary>Latest active-route refresh started explicitly or after a session became ready
    /// or draining. Concurrent requests join an already running refresh.</summary>
    public Task LastRouteRefresh
    {
        get { lock (_gate) return _lastRouteRefresh; }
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

    /// <summary>Creates a plan-first module install action for an available library offer,
    /// mapping its module id and offered version to <see cref="ModuleInstallRequest"/>. Consent
    /// stays owned by <see cref="Consent"/> and planning/applying by <see cref="ModuleActions"/>;
    /// the library surface itself never authorizes or executes an install.</summary>
    public PlannedActionViewModel<ModuleInstallPlanView, ModuleInstallOutcome> CreateLibraryInstall(
        LibraryInstallRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ModuleActions.CreateInstall(new ModuleInstallRequest(
            request.ModuleId,
            Version: request.Version));
    }

    /// <summary>Creates a plan-first package install or update action only when
    /// <paramref name="surfaceId"/> is the current routed screen and <paramref name="itemId"/>
    /// identifies exactly one compatible, uninstalled offer with a revision in the live surface
    /// snapshot. Updates are non-destructive installs of the newer offer; <see cref="SurfacePackageReview.IsUpdate"/>
    /// reflects the live snapshot and nothing is assigned. Planning and applying revalidate the same
    /// live selection before calling the optional <see cref="ISurfaceInstallApi"/>; grants stay
    /// owned by <see cref="Consent"/> and progress by the shared <see cref="Operations"/> board.</summary>
    public bool TryCreateSurfaceInstall(
        string surfaceId,
        string itemId,
        out SurfacePackageReview? review,
        out ApiError? error) =>
        TryCreateSurfacePackage(surfaceId, itemId, remove: false, out review, out error);

    /// <summary>Creates a plan-first package removal action only when <paramref name="surfaceId"/>
    /// is the current routed screen and <paramref name="itemId"/> identifies exactly one installed,
    /// removable, Rook-managed package with an exact title, target and revision in the live surface
    /// snapshot. Planning and applying revalidate the same live selection before calling the
    /// optional <see cref="ISurfaceInstallApi"/>; grants stay owned by <see cref="Consent"/> and
    /// progress by the shared <see cref="Operations"/> board.</summary>
    public bool TryCreateSurfaceRemove(
        string surfaceId,
        string itemId,
        out SurfacePackageReview? review,
        out ApiError? error) =>
        TryCreateSurfacePackage(surfaceId, itemId, remove: true, out review, out error);

    private bool TryCreateSurfacePackage(
        string surfaceId,
        string itemId,
        bool remove,
        out SurfacePackageReview? review,
        out ApiError? error)
    {
        review = null;
        error = ValidateSurfacePackageSelection(
            surfaceId,
            itemId,
            remove,
            expectedRevision: null,
            out var request,
            out var selection);
        if (error is not null || request is null || selection is null)
            return false;
        if (Session.Api is not ISurfaceInstallApi installApi)
        {
            error = SurfacePackageUnavailable(remove);
            return false;
        }
        var captured = request;
        var action = new PlannedActionViewModel<EffectPlanView, bool>(
            _consent,
            Operations,
            ct =>
            {
                var invalid = ValidateSurfacePackageSelection(
                    captured.SurfaceId,
                    captured.ItemId,
                    remove,
                    captured.Revision,
                    out _,
                    out _);
                if (invalid is not null)
                    throw new ApiException(invalid);
                return installApi.PlanSurfaceInstallAsync(captured, ct);
            },
            (plan, grant, key, ct) =>
            {
                var invalid = ValidateSurfacePackageSelection(
                    captured.SurfaceId,
                    captured.ItemId,
                    remove,
                    captured.Revision,
                    out _,
                    out _);
                if (invalid is not null)
                    throw new ApiException(invalid);
                return installApi.InstallSurfacePackageAsync(captured, grant, key, ct);
            });
        review = new SurfacePackageReview(
            action,
            selection.Title,
            selection.Target,
            selection.IsUpdate,
            remove);
        return true;
    }

    /// <summary>Creates a plan-first surface form action only when <paramref name="surfaceId"/>
    /// and <paramref name="itemId"/> resolve exactly one live editable form whose revision and
    /// canonical editable values match <paramref name="request"/>. Planning and applying
    /// revalidate the same live snapshot before calling the optional <see cref="ISurfaceFormApi"/>;
    /// grants stay owned by <see cref="Consent"/> and progress by the shared
    /// <see cref="Operations"/> board. Raw values are carried only to the reviewed change summary
    /// and the host request; they are never logged or included in local refusals.</summary>
    public bool TryCreateSurfaceForm(
        string surfaceId,
        string itemId,
        SurfaceFormRequest request,
        out SurfaceFormReview? review,
        out ApiError? error)
    {
        review = null;
        error = ValidateSurfaceFormSelection(
            surfaceId,
            itemId,
            request,
            out var item,
            out _,
            out var canonical,
            out var changes);
        if (error is not null || item is null || canonical is null || changes is null)
            return false;
        if (Session.Api is not ISurfaceFormApi formApi)
        {
            error = SurfaceFormUnavailable();
            return false;
        }
        var captured = canonical;
        var action = new PlannedActionViewModel<EffectPlanView, bool>(
            _consent,
            Operations,
            ct =>
            {
                var invalid = ValidateSurfaceFormSelection(
                    captured.SurfaceId,
                    captured.ItemId,
                    captured,
                    out _,
                    out _,
                    out _,
                    out _);
                if (invalid is not null)
                    throw new ApiException(invalid);
                return formApi.PlanSurfaceFormAsync(captured, ct);
            },
            (plan, grant, key, ct) =>
            {
                var invalid = ValidateSurfaceFormSelection(
                    captured.SurfaceId,
                    captured.ItemId,
                    captured,
                    out _,
                    out _,
                    out _,
                    out _);
                if (invalid is not null)
                    throw new ApiException(invalid);
                return formApi.SubmitSurfaceFormAsync(captured, grant, key, ct);
            });
        review = new SurfaceFormReview(
            action,
            string.IsNullOrWhiteSpace(item.Title) ? itemId : item.Title.Trim(),
            captured.Revision,
            item.Form!.Submit!.Trim(),
            changes);
        return true;
    }

    private sealed record SurfacePackageSelection(string Title, string Target, bool IsUpdate);

    private ApiError? ValidateSurfacePackageSelection(
        string surfaceId,
        string itemId,
        bool remove,
        string? expectedRevision,
        out SurfaceInstallRequest? request,
        out SurfacePackageSelection? selection)
    {
        request = null;
        selection = null;
        var verb = remove ? "removing" : "installing";
        if (string.IsNullOrWhiteSpace(surfaceId) || string.IsNullOrWhiteSpace(itemId))
            return new ApiError(
                ApiErrorCodes.ArgumentInvalid,
                remove
                    ? "A surface removal request requires a surface id and an item id."
                    : "A surface install request requires a surface id and an item id.");
        if (CurrentRoute is not SurfaceRoute route
            || !string.Equals(route.SurfaceId, surfaceId, StringComparison.Ordinal))
        {
            return SurfacePackageRefused(
                surfaceId,
                itemId,
                "surface.changed",
                $"The surface is no longer the active route; return to it before {verb}.");
        }
        var surface = SurfaceRouting.FindScreen(Library.Surfaces, surfaceId);
        if (surface is null)
        {
            return SurfacePackageRefused(
                surfaceId,
                itemId,
                "surface.unavailable",
                $"The surface is no longer available; refresh before {verb}.");
        }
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
        if (matches != 1 || match?.Package is not { } package)
        {
            return new ApiError(
                ApiErrorCodes.NotFound,
                remove
                    ? "The installed package is no longer available; refresh before removing."
                    : "The surface offer is no longer available; refresh before installing.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["surfaceId"] = surfaceId,
                    ["itemId"] = itemId,
                });
        }
        if (remove)
        {
            if (!package.Installed)
                return SurfacePackageRefused(
                    surfaceId,
                    itemId,
                    "package.not-installed",
                    "Only an installed package can be removed.");
            if (!package.CanRemove)
                return SurfacePackageRefused(
                    surfaceId,
                    itemId,
                    "package.not-removable",
                    "The package is not removable from this host.");
            if (string.IsNullOrWhiteSpace(package.Revision))
                return SurfacePackageRefused(
                    surfaceId,
                    itemId,
                    "package.revision-missing",
                    "The installed package does not identify a removable revision.");
            if (string.IsNullOrWhiteSpace(match.Title))
                return SurfacePackageRefused(
                    surfaceId,
                    itemId,
                    "item.title-missing",
                    "The installed package does not have a display title.");
            if (string.IsNullOrWhiteSpace(package.Target))
                return SurfacePackageRefused(
                    surfaceId,
                    itemId,
                    "package.target-missing",
                    "The installed package does not identify its target.");
            if (expectedRevision is not null
                && !string.Equals(expectedRevision, package.Revision, StringComparison.Ordinal))
            {
                return SurfacePackageRefused(
                    surfaceId,
                    itemId,
                    "package.changed",
                    "The installed package changed after it was reviewed; refresh and review the current package.");
            }
            request = new SurfaceInstallRequest(surfaceId, itemId, package.Revision) { Remove = true };
            selection = new SurfacePackageSelection(
                match.Title.Trim(),
                package.Target.Trim(),
                IsUpdate: false);
            return null;
        }
        if (package.Installed)
        {
            return SurfacePackageRefused(
                surfaceId,
                itemId,
                "offer.installed",
                "The package is already installed.");
        }
        if (!package.Compatible)
        {
            return SurfacePackageRefused(
                surfaceId,
                itemId,
                "offer.incompatible",
                "The package is not compatible with this host.");
        }
        if (string.IsNullOrWhiteSpace(package.Revision))
        {
            return SurfacePackageRefused(
                surfaceId,
                itemId,
                "offer.revision-missing",
                "The surface offer does not identify an installable revision.");
        }
        if (expectedRevision is not null
            && !string.Equals(expectedRevision, package.Revision, StringComparison.Ordinal))
        {
            return SurfacePackageRefused(
                surfaceId,
                itemId,
                "offer.changed",
                "The surface offer changed after it was reviewed; refresh and review the current offer.");
        }
        request = new SurfaceInstallRequest(surfaceId, itemId, package.Revision);
        selection = new SurfacePackageSelection(
            string.IsNullOrWhiteSpace(match.Title) ? itemId : match.Title.Trim(),
            package.Target?.Trim() ?? string.Empty,
            !string.IsNullOrWhiteSpace(package.UpdateFrom));
        return null;
    }

    private static ApiError SurfacePackageRefused(
        string surfaceId,
        string itemId,
        string reason,
        string message) =>
        new(
            ApiErrorCodes.PlanNotApplicable,
            message,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["surfaceId"] = surfaceId,
                ["itemId"] = itemId,
                ["reason"] = reason,
            });

    private static ApiError SurfacePackageUnavailable(bool remove) =>
        new(
            ApiErrorCodes.CapabilityUnavailable,
            remove
                ? "Surface package removal is not provided by the connected host."
                : "Surface package installation is not provided by the connected host.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operation"] = remove ? "surface.remove" : "surface.install",
                ["missingApi"] = nameof(ISurfaceInstallApi),
            });

    private ApiError? ValidateSurfaceFormSelection(
        string surfaceId,
        string itemId,
        SurfaceFormRequest? request,
        out SurfaceItem? item,
        out SurfaceForm? form,
        out SurfaceFormRequest? canonical,
        out IReadOnlyList<SurfaceFormFieldReview>? changes)
    {
        item = null;
        form = null;
        canonical = null;
        changes = null;
        if (string.IsNullOrWhiteSpace(surfaceId)
            || string.IsNullOrWhiteSpace(itemId)
            || request is null)
        {
            return new ApiError(
                ApiErrorCodes.ArgumentInvalid,
                "A surface form request requires a surface id, an item id and values.");
        }
        if (request.Values is null)
            return new ApiError(ApiErrorCodes.ArgumentInvalid, "The surface form values are required.");
        var surface = FindSupportedSurface(Library.Surfaces, surfaceId);
        if (surface is null)
        {
            return SurfaceFormRefused(
                surfaceId,
                itemId,
                "surface.unavailable",
                "The surface is no longer available; refresh before submitting the form.");
        }
        SurfaceItem? match = null;
        var matches = 0;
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
        if (matches != 1 || match is null)
        {
            return new ApiError(
                ApiErrorCodes.NotFound,
                "The form item is no longer available; refresh before submitting the form.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["surfaceId"] = surfaceId,
                    ["itemId"] = itemId,
                });
        }
        if (!string.Equals(request.SurfaceId, surfaceId, StringComparison.Ordinal)
            || !string.Equals(request.ItemId, itemId, StringComparison.Ordinal))
        {
            return SurfaceFormRefused(
                surfaceId,
                itemId,
                "form.request-mismatch",
                "The form request does not match the selected item.");
        }
        var liveForm = match.Form;
        if (liveForm is null)
        {
            return SurfaceFormRefused(
                surfaceId,
                itemId,
                "form.read-only",
                "This item does not provide a form.");
        }
        if (string.IsNullOrWhiteSpace(liveForm.Submit))
        {
            return SurfaceFormRefused(
                surfaceId,
                itemId,
                "form.read-only",
                "This form is read-only and cannot be submitted.");
        }
        if (!IsFormRevision(request.Revision))
        {
            return SurfaceFormRefused(
                surfaceId,
                itemId,
                "form.revision-invalid",
                "The form revision is missing or invalid.");
        }
        if (!string.Equals(liveForm.Revision, request.Revision, StringComparison.Ordinal)
            || !IsFormRevision(liveForm.Revision))
        {
            return SurfaceFormRefused(
                surfaceId,
                itemId,
                "form.changed",
                "The form changed after it was opened; refresh and review the current fields.");
        }
        if (liveForm.Fields is null || liveForm.Fields.Count > 32)
        {
            return SurfaceFormRefused(
                surfaceId,
                itemId,
                "form.invalid",
                "The form definition is invalid.");
        }
        var editable = new List<SettingField>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in liveForm.Fields)
        {
            if (field is null
                || string.IsNullOrWhiteSpace(field.Name)
                || field.Name.Length > 512
                || field.Name.Any(char.IsControl)
                || !names.Add(field.Name)
                || string.IsNullOrWhiteSpace(field.Label)
                || field.Label.Length > 512
                || field.Label.Any(char.IsControl)
                || !IsSupportedFieldType(field.Type)
                || field.Type == "enum" && !ValidChoices(field.Choices))
            {
                return SurfaceFormRefused(
                    surfaceId,
                    itemId,
                    "form.invalid",
                    "The form definition is invalid.");
            }
            if (!field.ReadOnly)
                editable.Add(field);
        }
        if (request.Values.Count != editable.Count)
        {
            return SurfaceFormRefused(
                surfaceId,
                itemId,
                "form.values-mismatch",
                "The form values must match the editable fields exactly.");
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var reviewed = new List<SurfaceFormFieldReview>(editable.Count);
        var canonicalMatchesRequest = true;
        foreach (var field in editable)
        {
            if (!request.Values.TryGetValue(field.Name, out var raw))
            {
                return SurfaceFormRefused(
                    surfaceId,
                    itemId,
                    "form.values-mismatch",
                    "The form values must match the editable fields exactly.");
            }
            if (!TryCanonicalFormValue(field, raw, out var value, out var reason))
            {
                return SurfaceFormRefused(
                    surfaceId,
                    itemId,
                    "form.value-invalid",
                    $"{field.Label} {reason}");
            }
            if (!string.Equals(raw, value, StringComparison.Ordinal))
                canonicalMatchesRequest = false;
            values[field.Name] = value;
            reviewed.Add(new SurfaceFormFieldReview(field.Name, field.Label, value));
        }
        canonical = canonicalMatchesRequest
            ? request
            : new SurfaceFormRequest(surfaceId, itemId, liveForm.Revision!, values);
        item = match;
        form = liveForm;
        changes = reviewed;
        return null;
    }

    private static bool ValidChoices(IReadOnlyList<string>? choices) =>
        choices is { Count: > 0 and <= 128 }
        && choices.All(choice => IsSingleLineFormValue(choice, 512))
        && choices.Distinct(StringComparer.Ordinal).Count() == choices.Count;

    private static bool IsSupportedFieldType(string? type) =>
        type is "string" or "int" or "bool" or "enum";

    private static bool IsFormRevision(string? revision)
    {
        if (string.IsNullOrEmpty(revision) || revision.Length > 128)
            return false;
        foreach (var character in revision)
        {
            if (!char.IsAsciiLetterOrDigit(character)
                && character is not ('.' or '_' or ':' or '-'))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsSingleLineFormValue(string? value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximumLength
        && value.All(character => !char.IsControl(character));

    private static bool TryCanonicalFormValue(
        SettingField field,
        string? raw,
        out string value,
        out string reason)
    {
        value = string.Empty;
        switch (field.Type)
        {
            case "string":
                if (!IsSingleLineFormValue(raw, 512))
                {
                    reason = "must be a non-empty single-line value of at most 512 characters.";
                    return false;
                }
                value = raw!;
                reason = string.Empty;
                return true;
            case "int":
                if (raw is null
                    || raw.Length == 0
                    || raw.Length > 512
                    || !int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
                {
                    reason = "must be a whole number.";
                    return false;
                }
                value = parsed.ToString(CultureInfo.InvariantCulture);
                reason = string.Empty;
                return true;
            case "bool":
                if (raw is "true" or "false")
                {
                    value = raw;
                    reason = string.Empty;
                    return true;
                }
                reason = "must be true or false.";
                return false;
            case "enum":
                if (raw is null || field.Choices is null || !field.Choices.Contains(raw, StringComparer.Ordinal))
                {
                    reason = "must be one of the available choices.";
                    return false;
                }
                value = raw;
                reason = string.Empty;
                return true;
            default:
                reason = "has an unsupported type.";
                return false;
        }
    }

    private static ModuleSurface? FindSupportedSurface(IReadOnlyList<ModuleSurface>? surfaces, string surfaceId)
    {
        if (surfaces is null)
            return null;
        foreach (var surface in surfaces)
        {
            if (SurfaceRouting.IsSupported(surface)
                && string.Equals(surface!.Id, surfaceId, StringComparison.Ordinal))
            {
                return surface;
            }
        }
        return null;
    }

    private static ApiError SurfaceFormRefused(
        string surfaceId,
        string itemId,
        string reason,
        string message) =>
        new(
            ApiErrorCodes.PlanNotApplicable,
            message,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["surfaceId"] = surfaceId,
                ["itemId"] = itemId,
                ["reason"] = reason,
            });

    private static ApiError SurfaceFormUnavailable() =>
        new(
            ApiErrorCodes.CapabilityUnavailable,
            "Surface forms are not provided by the connected host.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operation"] = "surface.form",
                ["missingApi"] = nameof(ISurfaceFormApi),
            });

    /// <summary>Navigates to the game workspace for a library row when it carries a known
    /// navigation game id. Shared by the Library and Play surfaces. Returns false without
    /// navigating when no known ecosystem game id is established, such as an available registry
    /// offer with no installed mapping.</summary>
    public bool OpenLibraryRow(LibraryGameRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var gameId = row.NavigationGameId;
        if (string.IsNullOrWhiteSpace(gameId))
            return false;
        NavigateTo(new GameRoute(gameId));
        return true;
    }

    /// <summary>Explicitly refreshes the active route's data surface, retrying a previous failure
    /// and reading fresh host state. Concurrent requests for the same active route join the route
    /// work already in flight instead of starting a duplicate load.</summary>
    public async Task RefreshCurrentRouteAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var route = CurrentRoute;
        lock (_gate)
        {
            if (_disposed)
                return;
        }
        if (IsRouteDataBlocked)
            return;
        var task = StartOrJoinRouteWork(route, force: true, ct);
        lock (_gate)
        {
            if (_disposed)
                return;
            _lastRouteRefresh = task;
        }
        await task.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _routeWork = null;
            _routeWorkRoute = null;
        }
        Session.Changed -= OnSessionChanged;
        Session.StateChanged -= OnSessionStateChanged;
        Navigation.Changed -= OnNavigationChanged;
        Navigation.DiagnosticRaised -= OnNavigationDiagnostic;
        Overview.Changed -= OnOverviewChanged;
        GameWorkspace.Changed -= OnGameWorkspaceChanged;
        Library.PropertyChanged -= OnLibraryPropertyChanged;
        Overview.Dispose();
        GameWorkspace.Dispose();
        Library.Dispose();
        _libraryTriggerSource.Dispose();
        Modules.Dispose();
        OperationsList.Dispose();
        Settings.Dispose();
        Doctor.Dispose();
    }

    private bool IsRouteDataBlocked =>
        Session.State is DaemonConnectionState.Unavailable or DaemonConnectionState.RestartRequired;

    private void ActivateCurrentRoute()
    {
        var route = CurrentRoute;
        if (IsRouteDataBlocked)
        {
            if (route is GameRoute blockedGame)
                Overview.SelectGame(blockedGame.GameId);
            else if (route is GameContentRoute blockedContent)
                Overview.SelectGame(blockedContent.GameId);
            return;
        }
        switch (route)
        {
            case OverviewRoute:
            case LibraryRoute:
            case DiscoverRoute:
            case ModulesRoute:
            case OperationsRoute:
            case SettingsRoute:
            case DiagnosticsRoute:
                break;
            case SurfaceRoute surface:
                if (Library.HasLoaded && !ValidateSurfaceAvailable(surface.SurfaceId))
                    return;
                break;
            case GameRoute game:
                Overview.SelectGame(game.GameId);
                if (!IsCurrentRouteGame(game.GameId))
                    return;
                break;
            case GameContentRoute content:
                Overview.SelectGame(content.GameId);
                if (!IsCurrentRouteGame(content.GameId))
                    return;
                break;
            default:
                return;
        }
        StartRouteActivation(route);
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

    private void OnSessionStateChanged(DaemonConnectionState state)
    {
        DaemonConnectionState previous;
        lock (_gate)
        {
            if (_disposed)
                return;
            previous = _observedSessionState;
            _observedSessionState = state;
        }
        if (previous == state || state is not (DaemonConnectionState.Ready or DaemonConnectionState.Draining))
            return;
        _ = RefreshRouteAfterSessionTransitionAsync();
    }

    private async Task RefreshRouteAfterSessionTransitionAsync()
    {
        try
        {
            await RefreshCurrentRouteAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            bool disposed;
            lock (_gate)
                disposed = _disposed;
            if (!disposed)
                ShowError(ErrorPresenter.Present(exception));
        }
    }

    private void OnNavigationChanged()
    {
        OnPropertyChanged(nameof(CurrentRoute));
        OnPropertyChanged(nameof(IsOverviewRouteActive));
        OnPropertyChanged(nameof(IsGameRouteActive));
        OnPropertyChanged(nameof(IsLibraryRouteActive));
        OnPropertyChanged(nameof(IsDiscoverRouteActive));
        OnPropertyChanged(nameof(IsSurfaceRouteActive));
        OnPropertyChanged(nameof(ActiveSurface));
        OnPropertyChanged(nameof(IsModulesRouteActive));
        OnPropertyChanged(nameof(IsOperationsRouteActive));
        OnPropertyChanged(nameof(IsSettingsRouteActive));
        OnPropertyChanged(nameof(IsDiagnosticsRouteActive));
        ActivateCurrentRoute();
    }

    private void OnLibraryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName)
            && !string.Equals(e.PropertyName, nameof(LibraryViewModel.Surfaces), StringComparison.Ordinal))
        {
            return;
        }
        OnPropertyChanged(nameof(SurfaceScreens));
        OnPropertyChanged(nameof(CatalogSurface));
        OnPropertyChanged(nameof(ActiveSurface));
        ValidateCurrentSurfaceRoute();
    }

    private void ValidateCurrentSurfaceRoute()
    {
        if (Navigation.CurrentRoute is SurfaceRoute route)
            ValidateSurfaceAvailable(route.SurfaceId);
    }

    private bool ValidateSurfaceAvailable(string surfaceId)
    {
        if (!Library.HasLoaded)
            return true;
        if (SurfaceRouting.FindScreen(Library.Surfaces, surfaceId) is not null)
            return true;
        var existing = SurfaceRouting.FindAny(Library.Surfaces, surfaceId);
        var unsupported = existing is not null && !SurfaceRouting.IsScreen(existing);
        return !Navigation.ReportSurfaceUnavailable(surfaceId, unsupported);
    }

    private bool IsCurrentRouteSurface(string surfaceId) =>
        Navigation.CurrentRoute is SurfaceRoute surface
        && string.Equals(surface.SurfaceId, surfaceId, StringComparison.Ordinal);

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

    private void StartRouteActivation(ShellRoute route)
    {
        if (route is GameRoute or GameContentRoute)
        {
            string? gameId = null;
            if (route is GameRoute game)
                gameId = game.GameId;
            else if (route is GameContentRoute content)
                gameId = content.GameId;
            if (gameId is null || !IsCurrentRouteGame(gameId))
                return;
        }
        var task = StartOrJoinRouteWork(route, force: false, CancellationToken.None);
        lock (_gate)
        {
            if (_disposed)
                return;
            switch (route)
            {
                case OverviewRoute:
                    _lastOverviewActivation = task;
                    break;
                case GameRoute:
                case GameContentRoute:
                    _lastGameActivation = task;
                    break;
                case LibraryRoute:
                    _lastLibraryActivation = task;
                    break;
                case SurfaceRoute:
                    _lastSurfaceActivation = task;
                    break;
                case DiscoverRoute:
                    _lastDiscoverActivation = task;
                    break;
                case ModulesRoute:
                    _lastModulesActivation = task;
                    break;
                case OperationsRoute:
                    _lastOperationsActivation = task;
                    break;
                case SettingsRoute:
                    _lastSettingsActivation = task;
                    break;
                case DiagnosticsRoute:
                    _lastDiagnosticsActivation = task;
                    break;
            }
        }
    }

    private Task StartOrJoinRouteWork(ShellRoute route, bool force, CancellationToken ct)
    {
        TaskCompletionSource completion;
        lock (_gate)
        {
            if (_disposed)
                return Task.CompletedTask;
            if (_routeWork is { IsCompleted: false } && Equals(_routeWorkRoute, route))
                return _routeWork;
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _routeWorkRoute = route;
            _routeWork = completion.Task;
        }
        _ = ExecuteRouteWorkAsync(route, force, ct, completion);
        return completion.Task;
    }

    private async Task ExecuteRouteWorkAsync(
        ShellRoute route,
        bool force,
        CancellationToken ct,
        TaskCompletionSource completion)
    {
        try
        {
            await ExecuteRouteWorkCoreAsync(route, force, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            bool disposed;
            lock (_gate)
                disposed = _disposed;
            if (!disposed)
                ShowError(ErrorPresenter.Present(exception));
        }
        finally
        {
            completion.TrySetResult();
            lock (_gate)
            {
                if (ReferenceEquals(_routeWork, completion.Task))
                {
                    _routeWork = null;
                    _routeWorkRoute = null;
                }
            }
        }
    }

    private async Task ExecuteRouteWorkCoreAsync(ShellRoute route, bool force, CancellationToken ct)
    {
        if (IsRouteDataBlocked)
            return;
        switch (route)
        {
            case OverviewRoute:
                if (force)
                    await Overview.RefreshAsync(ct).ConfigureAwait(false);
                else
                    await Overview.EnsureLoadedAsync(ct).ConfigureAwait(false);
                break;
            case GameRoute game:
                await ActivateGameRouteAsync(game.GameId, force, ct).ConfigureAwait(false);
                break;
            case GameContentRoute content:
                await ActivateGameRouteAsync(content.GameId, force, ct).ConfigureAwait(false);
                break;
            case LibraryRoute:
            case DiscoverRoute:
                await ActivateLibraryRouteAsync(force, ct).ConfigureAwait(false);
                break;
            case SurfaceRoute surface:
                await ActivateLibraryRouteAsync(force, ct).ConfigureAwait(false);
                if (IsCurrentRouteSurface(surface.SurfaceId))
                    ValidateSurfaceAvailable(surface.SurfaceId);
                break;
            case ModulesRoute:
                if (force)
                    await Modules.RefreshAsync(ct).ConfigureAwait(false);
                else
                    await Modules.EnsureLoadedAsync(ct).ConfigureAwait(false);
                break;
            case OperationsRoute:
                if (force)
                    await OperationsList.RefreshAsync(ct).ConfigureAwait(false);
                else
                    await OperationsList.EnsureLoadedAsync(ct).ConfigureAwait(false);
                break;
            case SettingsRoute:
                if (force)
                    await Settings.RefreshAsync(ct).ConfigureAwait(false);
                else
                    await Settings.EnsureLoadedAsync(ct).ConfigureAwait(false);
                break;
            case DiagnosticsRoute:
                await Doctor.RefreshAsync(ct).ConfigureAwait(false);
                break;
        }
    }

    private async Task ActivateGameRouteAsync(string gameId, bool force, CancellationToken ct)
    {
        if (!IsCurrentRouteGame(gameId))
            return;
        if (force && string.Equals(GameWorkspace.GameId, gameId, StringComparison.Ordinal))
            await GameWorkspace.RefreshAsync(ct).ConfigureAwait(false);
        else
            await GameWorkspace.SelectGameAsync(gameId, ct).ConfigureAwait(false);
    }

    private Task ActivateLibraryRouteAsync(bool force, CancellationToken ct) =>
        Task.WhenAll(RefreshLibraryTriggersAsync(force, ct),
            force ? Library.RefreshAsync(ct) : Library.EnsureLoadedAsync(ct));

    private async Task RefreshLibraryTriggersAsync(bool force, CancellationToken ct)
    {
        try
        {
            await _libraryTriggerSource.RefreshAsync(refresh: force, ct).ConfigureAwait(false);
        }
        catch (ApiException exception) when (
            exception.Error.Code == ApiErrorCodes.CapabilityUnavailable)
        {
            // Hosts without application-install trigger support still expose the library;
            // suggestions remain absent or keep the last committed host snapshot.
        }
        ct.ThrowIfCancellationRequested();
        Library.RefreshTriggers();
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
