using System.ComponentModel;
using System.Windows.Input;
using Re.Product.Api;
using Rook.Desktop.App.Threading;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One declared effect row shown in the consent dialog.</summary>
public sealed record ConsentEffectViewModel(string KindToken, string Scope, string Detail)
{
    /// <summary>Whether detail text is present.</summary>
    public bool HasDetail => Detail.Length > 0;
}

/// <summary>One required effect-kind confirmation checkbox.</summary>
public sealed class ConsentGrantItemViewModel : ObservableObject
{
    private bool _isConfirmed;

    /// <summary>Creates a required grant confirmation item.</summary>
    public ConsentGrantItemViewModel(EffectKind kind, string scope, string detail)
    {
        Kind = kind;
        KindToken = kind.ToString().ToLowerInvariant();
        Scope = scope;
        Detail = detail;
    }

    /// <summary>Effect kind confirmed by this item.</summary>
    public EffectKind Kind { get; }

    /// <summary>Lowercase effect kind token.</summary>
    public string KindToken { get; }

    /// <summary>Neutral scope of the matching effect.</summary>
    public string Scope { get; }

    /// <summary>Optional effect detail.</summary>
    public string Detail { get; }

    /// <summary>Whether the person explicitly confirmed this effect kind.</summary>
    public bool IsConfirmed
    {
        get => _isConfirmed;
        set => SetProperty(ref _isConfirmed, value);
    }
}

/// <summary>One plan fact row rendered inside a consent dialog.</summary>
public sealed record ConsentPlanFactViewModel(string Label, string Value);

/// <summary>Snapshot of the underlying action state used to project the dialog on the UI thread.</summary>
public sealed record ConsentActionSnapshot(
    DesktopActionPhase Phase,
    PresentedError? Error,
    IReadOnlyList<Effect> Effects,
    IReadOnlyList<EffectKind> RequiredGrants,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    string? PlanId,
    string? PlanHash,
    bool? PlanCanApply,
    string? StaleReason,
    bool CanPlan,
    bool CanApplyRaw,
    bool? HostEnforcesConsent,
    bool CanRetry,
    string? ResultText,
    bool RequiresPlanHashAcknowledgement = false,
    ModuleUnsandboxedPlanView? UnsandboxedPlan = null);

/// <summary>Modal consent dialog adapter. All grant construction, plan freshness validation and
/// exact approval checks remain in Core; this view model only renders the reviewed plan, tracks
/// explicit checkbox confirmations and forwards Plan/Apply/Retry calls on the UI thread. Closing
/// the dialog disposes its action without cancelling any host operation.</summary>
public sealed class ConsentDialogViewModel : ObservableObject, IDisposable
{
    private readonly ActionViewModelBase _action;
    private readonly Func<CancellationToken, Task>? _planAsync;
    private readonly Func<PlanApproval, CancellationToken, Task<OperationSession?>>? _applyOperationAsync;
    private readonly Func<PlanApproval, CancellationToken, Task<object?>>? _applyValueAsync;
    private readonly Func<CancellationToken, Task<OperationSession?>>? _retryOperationAsync;
    private readonly Func<ConsentActionSnapshot> _snapshot;
    private readonly UiThreadGate _gate;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private readonly bool _isPlanned;
    private readonly string _title;
    private readonly string _description;
    private IReadOnlyList<ConsentEffectViewModel> _effects = [];
    private IReadOnlyList<ConsentGrantItemViewModel> _grants = [];
    private IReadOnlyList<DiagnosticRowViewModel> _diagnostics = [];
    private IReadOnlyList<ConsentPlanFactViewModel> _unsandboxedFacts = [];
    private IReadOnlyList<string> _unsandboxedRisks = [];
    private IReadOnlyList<string> _unsandboxedWarnings = [];
    private ModuleUnsandboxedPlanView? _unsandboxedPlan;
    private bool _hasUnsandboxedPlan;
    private bool _hasUnsandboxedRisks;
    private bool _hasUnsandboxedWarnings;
    private bool _requiresPlanHashAcknowledgement;
    private bool _isPlanHashAcknowledged;
    private ErrorViewModel? _error;
    private string _phaseText = string.Empty;
    private string _planId = string.Empty;
    private string _planHash = string.Empty;
    private string _staleReason = string.Empty;
    private string _resultText = string.Empty;
    private string _planButtonLabel = "Plan";
    private bool _isBusy;
    private bool _isPlanning;
    private bool _isBlocked;
    private bool _isStale;
    private bool _planCannotApply;
    private bool _needsConsent;
    private bool _isComplete;
    private bool _hostEnforcesConsent;
    private bool _canReplan;
    private bool _canApply;
    private bool _canRetry;
    private bool _canClose = true;
    private bool _hasError;
    private bool _isClosed;
    private string? _lastPlanIdentity;
    private Task _planningTask = Task.CompletedTask;
    private int _refreshQueued;

    private ConsentDialogViewModel(
        ActionViewModelBase action,
        bool isPlanned,
        string title,
        string description,
        UiThreadGate gate,
        Func<PresentedError?, ErrorViewModel?> errorFactory,
        Func<CancellationToken, Task>? planAsync,
        Func<PlanApproval, CancellationToken, Task<OperationSession?>>? applyOperationAsync,
        Func<PlanApproval, CancellationToken, Task<object?>>? applyValueAsync,
        Func<CancellationToken, Task<OperationSession?>>? retryOperationAsync,
        Func<ConsentActionSnapshot> snapshot)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(errorFactory);
        ArgumentNullException.ThrowIfNull(snapshot);
        _action = action;
        _isPlanned = isPlanned;
        _title = title;
        _description = description;
        _gate = gate;
        _errorFactory = errorFactory;
        _planAsync = planAsync;
        _applyOperationAsync = applyOperationAsync;
        _applyValueAsync = applyValueAsync;
        _retryOperationAsync = retryOperationAsync;
        _snapshot = snapshot;
        PlanCommand = new AsyncRelayCommand(PlanAsync, () => CanReplan);
        ApplyCommand = new AsyncRelayCommand(ApplyAsync, () => CanApply);
        RetryCommand = new AsyncRelayCommand(RetryAsync, () => CanRetry);
        CloseCommand = new RelayCommand(Close, () => CanClose);
        _action.Changed += OnActionChanged;
        _action.PropertyChanged += OnActionPropertyChanged;
        Refresh();
    }

    /// <summary>Raised when the dialog closes, either by cancel or after handing an operation to the dock.</summary>
    public event Action? Closed;

    /// <summary>Raised with the tracked operation session as soon as an explicit Apply hands the
    /// reviewed plan to the host and before the dialog closes.</summary>
    public event Action<OperationSession>? OperationStarted;

    /// <summary>Dialog title.</summary>
    public string Title => _title;

    /// <summary>Dialog description.</summary>
    public string Description => _description;

    /// <summary>Declared effects for display.</summary>
    public IReadOnlyList<ConsentEffectViewModel> Effects
    {
        get => _effects;
        private set => SetProperty(ref _effects, value);
    }

    /// <summary>Required grant confirmation items.</summary>
    public IReadOnlyList<ConsentGrantItemViewModel> Grants
    {
        get => _grants;
        private set => SetProperty(ref _grants, value);
    }

    /// <summary>Plan diagnostics.</summary>
    public IReadOnlyList<DiagnosticRowViewModel> Diagnostics
    {
        get => _diagnostics;
        private set => SetProperty(ref _diagnostics, value);
    }

    /// <summary>All unsandboxed plan fields projected as label/value facts. Empty for other plans.</summary>
    public IReadOnlyList<ConsentPlanFactViewModel> UnsandboxedFacts
    {
        get => _unsandboxedFacts;
        private set => SetProperty(ref _unsandboxedFacts, value);
    }

    /// <summary>Risks declared by the reviewed unsandboxed plan.</summary>
    public IReadOnlyList<string> UnsandboxedRisks
    {
        get => _unsandboxedRisks;
        private set
        {
            if (SetProperty(ref _unsandboxedRisks, value))
                HasUnsandboxedRisks = value.Count > 0;
        }
    }

    /// <summary>Warnings declared by the reviewed unsandboxed plan.</summary>
    public IReadOnlyList<string> UnsandboxedWarnings
    {
        get => _unsandboxedWarnings;
        private set
        {
            if (SetProperty(ref _unsandboxedWarnings, value))
                HasUnsandboxedWarnings = value.Count > 0;
        }
    }

    /// <summary>The reviewed raw unsandboxed plan, when the dialog is showing one.</summary>
    public ModuleUnsandboxedPlanView? UnsandboxedPlan
    {
        get => _unsandboxedPlan;
        private set
        {
            if (SetProperty(ref _unsandboxedPlan, value))
                HasUnsandboxedPlan = value is not null;
        }
    }

    /// <summary>Whether unsandboxed plan facts are present.</summary>
    public bool HasUnsandboxedPlan
    {
        get => _hasUnsandboxedPlan;
        private set => SetProperty(ref _hasUnsandboxedPlan, value);
    }

    /// <summary>Whether the reviewed unsandboxed plan declares risks.</summary>
    public bool HasUnsandboxedRisks
    {
        get => _hasUnsandboxedRisks;
        private set => SetProperty(ref _hasUnsandboxedRisks, value);
    }

    /// <summary>Whether the reviewed unsandboxed plan declares warnings.</summary>
    public bool HasUnsandboxedWarnings
    {
        get => _hasUnsandboxedWarnings;
        private set => SetProperty(ref _hasUnsandboxedWarnings, value);
    }

    /// <summary>Whether apply requires explicit acknowledgement of the exact reviewed plan hash.</summary>
    public bool RequiresPlanHashAcknowledgement
    {
        get => _requiresPlanHashAcknowledgement;
        private set
        {
            if (SetProperty(ref _requiresPlanHashAcknowledgement, value))
            {
                OnPropertyChanged(nameof(ShowPlanHashAcknowledgement));
                OnPropertyChanged(nameof(PlanHashAcknowledgementText));
            }
        }
    }

    /// <summary>Whether the explicit plan-hash acknowledgement control is shown.</summary>
    public bool ShowPlanHashAcknowledgement =>
        RequiresPlanHashAcknowledgement && HasPlanIdentity;

    /// <summary>Label for the exact plan-hash acknowledgement checkbox.</summary>
    public string PlanHashAcknowledgementText => ShowPlanHashAcknowledgement
        ? $"I acknowledge this exact plan hash: {PlanHash}"
        : string.Empty;

    /// <summary>Whether the person explicitly acknowledged the exact reviewed plan hash.</summary>
    public bool IsPlanHashAcknowledged
    {
        get => _isPlanHashAcknowledged;
        set
        {
            if (SetProperty(ref _isPlanHashAcknowledged, value))
                RecomputeCanApply();
        }
    }

    /// <summary>Presented action or local error.</summary>
    public ErrorViewModel? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                _hasError = value is not null;
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    /// <summary>Whether an error is present.</summary>
    public bool HasError => _hasError;

    /// <summary>Current action phase text.</summary>
    public string PhaseText
    {
        get => _phaseText;
        private set => SetProperty(ref _phaseText, value);
    }

    /// <summary>Reviewed plan id.</summary>
    public string PlanId
    {
        get => _planId;
        private set
        {
            if (SetProperty(ref _planId, value))
            {
                OnPropertyChanged(nameof(HasPlanIdentity));
                OnPropertyChanged(nameof(ShowPlanHashAcknowledgement));
                OnPropertyChanged(nameof(PlanHashAcknowledgementText));
            }
        }
    }

    /// <summary>Reviewed plan hash.</summary>
    public string PlanHash
    {
        get => _planHash;
        private set
        {
            if (SetProperty(ref _planHash, value))
            {
                OnPropertyChanged(nameof(HasPlanIdentity));
                OnPropertyChanged(nameof(ShowPlanHashAcknowledgement));
                OnPropertyChanged(nameof(PlanHashAcknowledgementText));
            }
        }
    }

    /// <summary>Whether a reviewed plan identity (id or hash) is present for display.</summary>
    public bool HasPlanIdentity => !string.IsNullOrEmpty(PlanId) || !string.IsNullOrEmpty(PlanHash);

    /// <summary>Stable stale reason token.</summary>
    public string StaleReason
    {
        get => _staleReason;
        private set => SetProperty(ref _staleReason, value);
    }

    /// <summary>Displayed result for a direct-value single-step action.</summary>
    public string ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    /// <summary>Plan/Re-plan button label.</summary>
    public string PlanButtonLabel
    {
        get => _planButtonLabel;
        private set => SetProperty(ref _planButtonLabel, value);
    }

    /// <summary>Whether the action is planning or executing.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    /// <summary>Whether the plan request is in flight.</summary>
    public bool IsPlanning
    {
        get => _isPlanning;
        private set => SetProperty(ref _isPlanning, value);
    }

    /// <summary>Whether the plan reported it cannot be applied.</summary>
    public bool IsBlocked
    {
        get => _isBlocked;
        private set => SetProperty(ref _isBlocked, value);
    }

    /// <summary>Whether the plan is stale and requires a new plan.</summary>
    public bool IsStale
    {
        get => _isStale;
        private set => SetProperty(ref _isStale, value);
    }

    /// <summary>Whether a reviewed plan explicitly reported <c>CanApply=false</c>.</summary>
    public bool PlanCannotApply
    {
        get => _planCannotApply;
        private set => SetProperty(ref _planCannotApply, value);
    }

    /// <summary>Whether the action is awaiting explicit consent.</summary>
    public bool NeedsConsent
    {
        get => _needsConsent;
        private set => SetProperty(ref _needsConsent, value);
    }

    /// <summary>Whether a single-step value action succeeded.</summary>
    public bool IsComplete
    {
        get => _isComplete;
        private set => SetProperty(ref _isComplete, value);
    }

    /// <summary>Whether the host API enforces the consent grant itself.</summary>
    public bool HostEnforcesConsent
    {
        get => _hostEnforcesConsent;
        private set => SetProperty(ref _hostEnforcesConsent, value);
    }

    /// <summary>Whether the plan can be requested or requested again now.</summary>
    public bool CanReplan
    {
        get => _canReplan;
        private set
        {
            if (SetProperty(ref _canReplan, value))
                PlanCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether Apply is enabled: Core says the plan can apply, all required grants are
    /// explicitly confirmed and no request is in flight.</summary>
    public bool CanApply
    {
        get => _canApply;
        private set
        {
            if (SetProperty(ref _canApply, value))
                ApplyCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether a single-step operation start can be retried with the same key.</summary>
    public bool CanRetry
    {
        get => _canRetry;
        private set
        {
            if (SetProperty(ref _canRetry, value))
                RetryCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether the dialog can close without losing an in-flight host apply handoff.</summary>
    public bool CanClose
    {
        get => _canClose;
        private set
        {
            if (SetProperty(ref _canClose, value))
                CloseCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether all required grants were explicitly confirmed.</summary>
    public bool AllGrantsConfirmed =>
        Grants.All(item => item.IsConfirmed);

    /// <summary>Latest plan task started by opening or re-planning the dialog.</summary>
    public Task PlanningTask => _planningTask;

    /// <summary>Plan or Re-plan command.</summary>
    public AsyncRelayCommand PlanCommand { get; }

    /// <summary>Apply/Approve command.</summary>
    public AsyncRelayCommand ApplyCommand { get; }

    /// <summary>Retry command for failed single-step operation starts.</summary>
    public AsyncRelayCommand RetryCommand { get; }

    /// <summary>Close command; never cancels host work.</summary>
    public RelayCommand CloseCommand { get; }

    /// <summary>Creates a dialog for a plan-first action.</summary>
    public static ConsentDialogViewModel ForPlanned<TPlan, TResult>(
        PlannedActionViewModel<TPlan, TResult> action,
        UiThreadGate gate,
        Func<PresentedError?, ErrorViewModel?> errorFactory,
        string title = "Review action",
        string description = "Review the plan and confirm each required effect explicitly before applying.")
        where TPlan : EffectPlanView
    {
        ArgumentNullException.ThrowIfNull(action);
        return new ConsentDialogViewModel(
            action,
            isPlanned: true,
            title,
            description,
            gate,
            errorFactory,
            planAsync: ct => action.PlanAsync(ct),
            applyOperationAsync: (approval, ct) => action.ApplyAsync(approval, ct),
            applyValueAsync: null,
            retryOperationAsync: null,
            snapshot: () => new ConsentActionSnapshot(
                action.Phase,
                action.Error,
                action.Effects,
                action.RequiredGrants,
                action.PlanDiagnostics,
                action.Plan?.PlanId,
                action.Plan?.PlanHash,
                action.Plan?.CanApply,
                action.StaleReason,
                action.CanPlan,
                action.CanApply,
                HostEnforcesConsent: true,
                CanRetry: false,
                ResultText: null));
    }

    /// <summary>Creates a dialog for a plan-first unsandboxed module grant or revoke action. The
    /// entire reviewed plan is projected and explicit plan-hash acknowledgement is required in
    /// addition to each required Write/Execute grant; Core enforces the exact plan hash.</summary>
    public static ConsentDialogViewModel ForModuleUnsandboxed(
        PlannedActionViewModel<ModuleUnsandboxedPlanView, ModuleUnsandboxedOutcome> action,
        UiThreadGate gate,
        Func<PresentedError?, ErrorViewModel?> errorFactory,
        string title = "Review unsandboxed module action",
        string description = "Review the exact unsandboxed plan, acknowledge its plan hash and confirm each required effect explicitly before applying.")
    {
        ArgumentNullException.ThrowIfNull(action);
        return new ConsentDialogViewModel(
            action,
            isPlanned: true,
            title,
            description,
            gate,
            errorFactory,
            planAsync: ct => action.PlanAsync(ct),
            applyOperationAsync: (approval, ct) => action.ApplyAsync(approval, ct),
            applyValueAsync: null,
            retryOperationAsync: null,
            snapshot: () => new ConsentActionSnapshot(
                action.Phase,
                action.Error,
                action.Effects,
                action.RequiredGrants,
                action.PlanDiagnostics,
                action.Plan?.PlanId,
                action.Plan?.PlanHash,
                action.Plan?.CanApply,
                action.StaleReason,
                action.CanPlan,
                action.CanApply,
                HostEnforcesConsent: true,
                CanRetry: false,
                ResultText: null,
                RequiresPlanHashAcknowledgement: action.RequiresPlanHashAcknowledgement,
                UnsandboxedPlan: action.Plan));
    }

    /// <summary>Creates a dialog for a single-step operation action.</summary>
    public static ConsentDialogViewModel ForSingleStepOperation<TResult>(
        SingleStepOperationActionViewModel<TResult> action,
        UiThreadGate gate,
        Func<PresentedError?, ErrorViewModel?> errorFactory,
        string title = "Confirm action",
        string description = "Confirm every required effect explicitly before starting the operation.")
    {
        ArgumentNullException.ThrowIfNull(action);
        return new ConsentDialogViewModel(
            action,
            isPlanned: false,
            title,
            description,
            gate,
            errorFactory,
            planAsync: null,
            applyOperationAsync: (approval, ct) => action.ApproveAsync(approval, ct),
            applyValueAsync: null,
            retryOperationAsync: ct => action.RetryAsync(ct),
            snapshot: () => new ConsentActionSnapshot(
                action.Phase,
                action.Error,
                [],
                action.RequiredGrants,
                [],
                PlanId: null,
                PlanHash: null,
                PlanCanApply: null,
                StaleReason: null,
                CanPlan: false,
                action.CanApprove,
                action.HostEnforcesConsent,
                action.CanRetry,
                ResultText: null));
    }

    /// <summary>Creates a dialog for a single-step direct-value action.</summary>
    public static ConsentDialogViewModel ForSingleStepValue<TResult>(
        SingleStepValueActionViewModel<TResult> action,
        UiThreadGate gate,
        Func<PresentedError?, ErrorViewModel?> errorFactory,
        string title = "Confirm action",
        string description = "Confirm every required effect explicitly before applying the change.")
        where TResult : class
    {
        ArgumentNullException.ThrowIfNull(action);
        return new ConsentDialogViewModel(
            action,
            isPlanned: false,
            title,
            description,
            gate,
            errorFactory,
            planAsync: null,
            applyOperationAsync: null,
            applyValueAsync: async (approval, ct) =>
                await action.ApproveAsync(approval, ct).ConfigureAwait(true),
            retryOperationAsync: null,
            snapshot: () => new ConsentActionSnapshot(
                action.Phase,
                action.Error,
                [],
                action.RequiredGrants,
                [],
                PlanId: null,
                PlanHash: null,
                PlanCanApply: null,
                StaleReason: null,
                CanPlan: false,
                action.CanApprove,
                action.HostEnforcesConsent,
                CanRetry: false,
                action.Result?.ToString()));
    }

    /// <summary>Starts planning automatically when the dialog opens for a plan-first action.</summary>
    public Task BeginPlanningAsync()
    {
        if (_planAsync is null)
            return Task.CompletedTask;
        _planningTask = PlanCoreAsync();
        return _planningTask;
    }

    /// <summary>Requests a fresh plan, explicitly re-planning stale or blocked plans.</summary>
    public Task PlanAsync()
    {
        _planningTask = PlanCoreAsync();
        return _planningTask;
    }

    /// <summary>Applies the current action only when Apply is enabled and every required grant is
    /// explicitly confirmed. Exact grant construction and plan freshness validation stay in Core.</summary>
    public async Task ApplyAsync()
    {
        RefreshOnUiThread();
        if (!CanApply)
            return;
        var confirmed = Grants
            .Where(item => item.IsConfirmed)
            .Select(item => item.Kind)
            .ToArray();
        var acknowledgement = RequiresPlanHashAcknowledgement && IsPlanHashAcknowledged
            ? PlanHash
            : null;
        var approval = new PlanApproval(true, confirmed, acknowledgement);
        object? valueResult = null;
        OperationSession? session = null;
        try
        {
            if (_applyOperationAsync is not null)
                session = await _applyOperationAsync(approval, CancellationToken.None).ConfigureAwait(true);
            else if (_applyValueAsync is not null)
                valueResult = await _applyValueAsync(approval, CancellationToken.None).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _gate.Post(() =>
            {
                Error = _errorFactory(ErrorPresenter.Present(exception));
            });
        }
        RefreshOnUiThread();
        if (session is not null)
        {
            OperationStarted?.Invoke(session);
            Close();
            return;
        }
        if (valueResult is not null)
        {
            ResultText = valueResult.ToString() ?? "Done";
            IsComplete = true;
            OnPropertyChanged(nameof(ResultText));
            OnPropertyChanged(nameof(IsComplete));
        }
    }

    /// <summary>Explicitly retries a failed single-step operation start with the same stable key.</summary>
    public async Task RetryAsync()
    {
        RefreshOnUiThread();
        if (!CanRetry || _retryOperationAsync is null)
            return;
        OperationSession? session = null;
        try
        {
            session = await _retryOperationAsync(CancellationToken.None).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _gate.Post(() =>
            {
                Error = _errorFactory(ErrorPresenter.Present(exception));
            });
        }
        RefreshOnUiThread();
        if (session is not null)
            Close();
    }

    /// <summary>Closes the dialog without applying; raises <see cref="Closed"/> once.</summary>
    public void Close()
    {
        if (_isClosed)
            return;
        if (!CanClose)
            return;
        _isClosed = true;
        Closed?.Invoke();
    }

    /// <summary>Refreshes the dialog projection from the current action state.</summary>
    public void Refresh()
    {
        var snapshot = _snapshot();
        var phase = snapshot.Phase;
        var identity = (snapshot.PlanId ?? string.Empty) + "|" + (snapshot.PlanHash ?? string.Empty);
        var identityChanged = !string.Equals(identity, _lastPlanIdentity, StringComparison.Ordinal);
        var rebuildGrants = Grants.Count == 0
            || identityChanged
            || !Grants.Select(item => item.Kind).SequenceEqual(snapshot.RequiredGrants.Distinct().OrderBy(kind => kind));
        Effects = snapshot.Effects
            .Select(effect =>
            {
                var presentation = EffectPresentation.From(effect);
                return new ConsentEffectViewModel(
                    presentation.KindToken,
                    presentation.Scope,
                    presentation.Detail ?? string.Empty);
            })
            .ToArray();
        Diagnostics = snapshot.Diagnostics
            .Select(item => new DiagnosticRowViewModel(ErrorPresenter.PresentDiagnostic(item)))
            .ToArray();
        if (identityChanged)
            _isPlanHashAcknowledged = false;
        if (rebuildGrants)
        {
            foreach (var existing in Grants)
                existing.PropertyChanged -= OnGrantPropertyChanged;
            var effects = snapshot.Effects;
            Grants = snapshot.RequiredGrants
                .Distinct()
                .OrderBy(kind => kind)
                .Select(kind =>
                {
                    var match = effects.FirstOrDefault(effect => effect.Kind == kind);
                    var item = new ConsentGrantItemViewModel(
                        kind,
                        match?.Scope ?? string.Empty,
                        match?.Detail ?? string.Empty);
                    item.PropertyChanged += OnGrantPropertyChanged;
                    return item;
                })
                .ToArray();
            _lastPlanIdentity = identity;
        }
        RequiresPlanHashAcknowledgement = snapshot.RequiresPlanHashAcknowledgement;
        if (!RequiresPlanHashAcknowledgement)
            _isPlanHashAcknowledged = false;
        UnsandboxedPlan = snapshot.UnsandboxedPlan;
        if (snapshot.UnsandboxedPlan is { } unsandboxed)
        {
            UnsandboxedFacts = BuildUnsandboxedFacts(unsandboxed);
            UnsandboxedRisks = unsandboxed.Risks;
            UnsandboxedWarnings = unsandboxed.Warnings;
        }
        else
        {
            UnsandboxedFacts = [];
            UnsandboxedRisks = [];
            UnsandboxedWarnings = [];
        }
        PhaseText = phase.ToString();
        PlanId = snapshot.PlanId ?? string.Empty;
        PlanHash = snapshot.PlanHash ?? string.Empty;
        PlanCannotApply = snapshot.PlanCanApply == false && phase != DesktopActionPhase.Stale;
        IsStale = phase == DesktopActionPhase.Stale;
        StaleReason = snapshot.StaleReason ?? string.Empty;
        IsBlocked = phase == DesktopActionPhase.Blocked || PlanCannotApply;
        IsBusy = phase is DesktopActionPhase.Planning or DesktopActionPhase.Executing;
        IsPlanning = phase == DesktopActionPhase.Planning;
        NeedsConsent = phase == DesktopActionPhase.NeedsConsent || phase == DesktopActionPhase.Blocked;
        IsComplete = phase == DesktopActionPhase.Succeeded;
        HostEnforcesConsent = snapshot.HostEnforcesConsent == true;
        CanReplan = _isPlanned && snapshot.CanPlan && !_isClosed;
        CanClose = !_isClosed && phase != DesktopActionPhase.Executing;
        PlanButtonLabel = phase is DesktopActionPhase.Idle ? "Plan" : "Re-plan";
        CanRetry = _retryOperationAsync is not null && snapshot.CanRetry && !_isClosed;
        Error = _errorFactory(snapshot.Error);
        if (snapshot.ResultText is { Length: > 0 } result)
            ResultText = result;
        var allConfirmed = Grants.Count == 0 || Grants.All(item => item.IsConfirmed);
        var hashAcknowledged = !RequiresPlanHashAcknowledgement || _isPlanHashAcknowledged;
        CanApply = !_isClosed
            && snapshot.CanApplyRaw
            && !IsBusy
            && allConfirmed
            && hashAcknowledged
            && phase is DesktopActionPhase.NeedsConsent or DesktopActionPhase.Blocked;
        OnPropertyChanged(nameof(AllGrantsConfirmed));
        OnAllPropertiesChanged();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_isClosed)
        {
            // Closed already notified its owner; disposal still unhooks and disposes the action.
        }
        _isClosed = true;
        _action.Changed -= OnActionChanged;
        _action.PropertyChanged -= OnActionPropertyChanged;
        foreach (var existing in Grants)
            existing.PropertyChanged -= OnGrantPropertyChanged;
        _action.Dispose();
    }

    private async Task PlanCoreAsync()
    {
        if (_planAsync is null)
            return;
        ResetConfirmations();
        try
        {
            await _planAsync(CancellationToken.None).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _gate.Post(() =>
            {
                Error = _errorFactory(ErrorPresenter.Present(exception));
            });
        }
        RefreshOnUiThread();
    }

    private void ResetConfirmations()
    {
        foreach (var item in Grants)
            item.IsConfirmed = false;
        _isPlanHashAcknowledged = false;
        _lastPlanIdentity = null;
    }

    private void OnActionChanged() => ScheduleRefresh();

    private void OnActionPropertyChanged(object? sender, PropertyChangedEventArgs e) => ScheduleRefresh();

    private void OnGrantPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.Equals(e.PropertyName, nameof(ConsentGrantItemViewModel.IsConfirmed), StringComparison.Ordinal))
            return;
        OnPropertyChanged(nameof(AllGrantsConfirmed));
        RecomputeCanApply();
    }

    private void RecomputeCanApply()
    {
        var snapshot = _snapshot();
        var allConfirmed = Grants.Count == 0 || Grants.All(item => item.IsConfirmed);
        var hashAcknowledged = !snapshot.RequiresPlanHashAcknowledgement || _isPlanHashAcknowledged;
        CanApply = !_isClosed
            && snapshot.CanApplyRaw
            && !IsBusy
            && allConfirmed
            && hashAcknowledged
            && snapshot.Phase is DesktopActionPhase.NeedsConsent or DesktopActionPhase.Blocked;
    }

    private static IReadOnlyList<ConsentPlanFactViewModel> BuildUnsandboxedFacts(
        ModuleUnsandboxedPlanView plan)
    {
        static string Text(string? value) => string.IsNullOrWhiteSpace(value) ? "None" : value;
        return
        [
            new ConsentPlanFactViewModel("Action", Text(plan.Action)),
            new ConsentPlanFactViewModel("Module id", Text(plan.ModuleId)),
            new ConsentPlanFactViewModel("Version", Text(plan.Version)),
            new ConsentPlanFactViewModel("Can apply", plan.CanApply ? "yes" : "no"),
            new ConsentPlanFactViewModel("Canonical descriptor digest", Text(plan.CanonicalDescriptorDigest)),
            new ConsentPlanFactViewModel("Tree digest", Text(plan.TreeDigest)),
            new ConsentPlanFactViewModel("Package SHA-256", Text(plan.PackageSha256)),
            new ConsentPlanFactViewModel("Assembly", Text(plan.Assembly)),
            new ConsentPlanFactViewModel("Verification", Text(plan.Verification)),
            new ConsentPlanFactViewModel("Signer id", Text(plan.SignerId)),
            new ConsentPlanFactViewModel("Signer SHA-256", Text(plan.SignerSha256)),
            new ConsentPlanFactViewModel("Platform RID", Text(plan.PlatformRid)),
            new ConsentPlanFactViewModel("Profile scope", Text(plan.ProfileScope)),
            new ConsentPlanFactViewModel("Placement policy", Text(plan.PlacementPolicy)),
            new ConsentPlanFactViewModel("Role", Text(plan.Role)),
            new ConsentPlanFactViewModel("Placement", Text(plan.Placement)),
            new ConsentPlanFactViewModel("Grant state", Text(plan.GrantState)),
            new ConsentPlanFactViewModel("Grant id", Text(plan.GrantId)),
            new ConsentPlanFactViewModel(
                "Grant expires at",
                plan.GrantExpiresAt is { } expires ? Presentation.Timestamp(expires) : "None"),
            new ConsentPlanFactViewModel("Refusal code", Text(plan.RefusalCode)),
            new ConsentPlanFactViewModel("Refusal message", Text(plan.RefusalMessage)),
        ];
    }

    private void RefreshOnUiThread()
    {
        if (_gate.CheckAccess)
            Refresh();
        else
            _gate.Post(Refresh);
    }

    private void ScheduleRefresh()
    {
        if (_isClosed)
            return;
        if (_gate.CheckAccess)
        {
            Refresh();
            return;
        }
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 0)
        {
            _gate.Post(() =>
            {
                Interlocked.Exchange(ref _refreshQueued, 0);
                if (!_isClosed)
                    Refresh();
            });
        }
    }
}
