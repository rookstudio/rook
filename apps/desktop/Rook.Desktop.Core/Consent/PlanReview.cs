using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Consent;

/// <summary>Lifecycle phase of a reviewed plan.</summary>
public enum PlanConsentPhase
{
    /// <summary>No plan request is active.</summary>
    Idle,

    /// <summary>The read-only plan request is in flight.</summary>
    Planning,

    /// <summary>The plan can be applied after explicit approval of its required grants.</summary>
    ReadyForConsent,

    /// <summary>The plan reported it cannot be applied; diagnostics explain why.</summary>
    CannotApply,

    /// <summary>State changed after planning; a new plan is required.</summary>
    Stale,

    /// <summary>The approved apply call is in flight.</summary>
    Starting,

    /// <summary>The apply call returned an operation handle.</summary>
    Running,

    /// <summary>The apply call failed with a typed refusal.</summary>
    Failed,
}

/// <summary>Explicit person approval for a reviewed plan. Required grants must be confirmed
/// individually; plans that require explicit plan-hash acknowledgement additionally bind the
/// approval to the exact reviewed plan hash. Approval never adds effect kinds that the plan did
/// not require.</summary>
public sealed record PlanApproval(
    bool Confirmed,
    IReadOnlyList<EffectKind>? ConfirmedGrants = null,
    string? AcknowledgedPlanHash = null)
{
    /// <summary>An unconfirmed approval that cannot authorize any apply.</summary>
    public static PlanApproval NotApproved { get; } = new(false);

    /// <summary>Confirms every required grant of a review and explicitly acknowledges the exact
    /// reviewed plan hash.</summary>
    public static PlanApproval Confirm(EffectPlanView plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new PlanApproval(true, plan.RequiredGrants.ToArray(), plan.PlanHash);
    }

    /// <summary>Confirms exactly the supplied required grants for a planless single-step action.
    /// The grant builder still validates every required kind and ignores any extra approval.</summary>
    public static PlanApproval Confirm(IReadOnlyCollection<EffectKind> requiredGrants)
    {
        ArgumentNullException.ThrowIfNull(requiredGrants);
        return new PlanApproval(true, requiredGrants.ToArray());
    }
}

/// <summary>A reviewed plan bound to the state stamp it was planned at. The review becomes stale
/// on any state/catalog/resync event before apply and refuses to apply once stale or when the plan
/// reported <c>CanApply=false</c>.</summary>
public sealed class PlanReview<TPlan> : IDisposable
    where TPlan : EffectPlanView
{
    private readonly object _gate = new();
    private readonly ApplicationStateCoordinator? _state;
    private readonly long _resetVersion;
    private readonly bool _requiresPlanHashAcknowledgement;
    private PlanConsentPhase _phase;
    private string? _staleReason;
    private ApiError? _error;
    private string? _operationId;
    private bool _alreadyRunning;
    private bool _subscribed;
    private bool _disposed;

    internal PlanReview(
        TPlan plan,
        StateStamp? stamp,
        long resetVersion,
        PlanConsentPhase phase,
        string? staleReason,
        ApplicationStateCoordinator? state,
        bool requiresPlanHashAcknowledgement = false)
    {
        Plan = plan;
        Stamp = stamp;
        _resetVersion = resetVersion;
        _phase = phase;
        _staleReason = staleReason;
        _state = state;
        _requiresPlanHashAcknowledgement = requiresPlanHashAcknowledgement;
        IdempotencyKey = "act_" + Guid.NewGuid().ToString("n");
        if (phase is PlanConsentPhase.ReadyForConsent or PlanConsentPhase.CannotApply)
            Subscribe();
    }

    /// <summary>Raised when the review phase, error or operation binding changes.</summary>
    public event Action? Changed;

    /// <summary>The reviewed plan value.</summary>
    public TPlan Plan { get; }

    /// <summary>State stamp captured when planning began, or null when no state coordinator is
    /// attached.</summary>
    public StateStamp? Stamp { get; }

    /// <summary>Stable idempotency key reused for retries of this reviewed logical action.</summary>
    public string IdempotencyKey { get; }

    /// <summary>Effects declared by the plan.</summary>
    public IReadOnlyList<Effect> Effects => Plan.Effects;

    /// <summary>Effect kinds the person must explicitly confirm.</summary>
    public IReadOnlyList<EffectKind> RequiredGrants => Plan.RequiredGrants;

    /// <summary>Structured plan diagnostics.</summary>
    public IReadOnlyList<ApiDiagnostic> Diagnostics => Plan.Diagnostics;

    /// <summary>Whether apply additionally requires explicit acknowledgement of the exact
    /// <see cref="EffectPlanView.PlanHash"/> in <see cref="PlanApproval.AcknowledgedPlanHash"/>.</summary>
    public bool RequiresPlanHashAcknowledgement => _requiresPlanHashAcknowledgement;

    /// <summary>Current review phase.</summary>
    public PlanConsentPhase Phase
    {
        get { lock (_gate) return _phase; }
    }

    /// <summary>Whether the plan is stale and requires a new plan request.</summary>
    public bool IsStale => Phase == PlanConsentPhase.Stale;

    /// <summary>Stable reason token when <see cref="IsStale"/> is true.</summary>
    public string? StaleReason
    {
        get { lock (_gate) return _staleReason; }
    }

    /// <summary>Typed apply failure or re-plan reason, redacted.</summary>
    public ApiError? Error
    {
        get { lock (_gate) return _error; }
    }

    /// <summary>Operation id returned by a successful apply call.</summary>
    public string? OperationId
    {
        get { lock (_gate) return _operationId; }
    }

    /// <summary>Whether the apply call joined an already running operation.</summary>
    public bool AlreadyRunning
    {
        get { lock (_gate) return _alreadyRunning; }
    }

    /// <summary>Whether the apply button may be enabled: the plan is applicable, still fresh and
    /// not yet handed to an apply call.</summary>
    public bool CanApply
    {
        get
        {
            lock (_gate)
                return Plan.CanApply && _phase == PlanConsentPhase.ReadyForConsent;
        }
    }

    internal long ResetVersion => _resetVersion;

    /// <summary>Stops observing state changes; call when the plan dialog is closed without apply.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        Unsubscribe();
    }

    internal ConsentGrant BeginApply(PlanApproval? approval)
    {
        ConsentGrant? grant = null;
        ApiException? failure = null;
        var changed = false;
        var unsubscribe = false;
        lock (_gate)
        {
            switch (_phase)
            {
                case PlanConsentPhase.Stale:
                    failure = PlanStaleLocked();
                    break;
                case PlanConsentPhase.Starting:
                case PlanConsentPhase.Running:
                    failure = new ApiException(new ApiError(
                        DesktopErrorCodes.PlanAlreadyApplied,
                        "The reviewed plan was already handed to an apply call; re-plan before applying again.",
                        PlanDetails()));
                    break;
                case PlanConsentPhase.Failed:
                    failure = _error is { } previous
                        ? new ApiException(previous)
                        : new ApiException(new ApiError(
                            ApiErrorCodes.Failed,
                            "The previous apply attempt failed; re-plan the action."));
                    break;
                case PlanConsentPhase.ReadyForConsent:
                case PlanConsentPhase.CannotApply:
                    if (StateChangedLocked())
                    {
                        _phase = PlanConsentPhase.Stale;
                        _staleReason = "state.changed";
                        _error = null;
                        changed = true;
                        unsubscribe = true;
                        failure = PlanStaleLocked();
                        break;
                    }
                    if (!Plan.CanApply || _phase == PlanConsentPhase.CannotApply)
                    {
                        if (_phase != PlanConsentPhase.CannotApply)
                        {
                            _phase = PlanConsentPhase.CannotApply;
                            changed = true;
                        }
                        failure = new ApiException(new ApiError(
                            ApiErrorCodes.PlanNotApplicable,
                            "The reviewed plan cannot be applied.",
                            PlanDetails(),
                            Plan.Diagnostics));
                        break;
                    }
                    if (approval is null || !approval.Confirmed)
                    {
                        failure = new ApiException(new ApiError(
                            ApiErrorCodes.ConsentRequired,
                            "Explicit approval is required before applying a reviewed plan.",
                            PlanDetails()));
                        break;
                    }
                    var required = Normalize(Plan.RequiredGrants);
                    var confirmed = approval.ConfirmedGrants ?? [];
                    var missing = required.Where(kind => !confirmed.Contains(kind)).ToArray();
                    if (missing.Length > 0)
                    {
                        var details = PlanDetails();
                        details["missing"] = string.Join(",", missing.Select(Token));
                        failure = new ApiException(new ApiError(
                            ApiErrorCodes.ConsentRequired,
                            "The approval does not confirm every required effect kind.",
                            details));
                        break;
                    }
                    if (_requiresPlanHashAcknowledgement
                        && !string.Equals(
                            approval.AcknowledgedPlanHash,
                            Plan.PlanHash,
                            StringComparison.Ordinal))
                    {
                        var details = PlanDetails();
                        details["required"] = "plan-hash-acknowledgement";
                        failure = new ApiException(new ApiError(
                            ApiErrorCodes.ConsentRequired,
                            "The approval must explicitly acknowledge the exact reviewed plan hash.",
                            details));
                        break;
                    }
                    _phase = PlanConsentPhase.Starting;
                    _error = null;
                    changed = true;
                    grant = new ConsentGrant(Plan.PlanId, Plan.PlanHash, required);
                    break;
                default:
                    failure = new ApiException(new ApiError(
                        DesktopErrorCodes.PlanStale,
                        "The plan has not completed planning."));
                    break;
            }
        }

        if (unsubscribe)
            Unsubscribe();
        if (changed)
            Notify();
        if (failure is not null)
            throw failure;
        return grant!;
    }

    internal void MarkStale(string reason, ApiError? error = null)
    {
        var notify = false;
        lock (_gate)
        {
            var allowed = _phase is PlanConsentPhase.ReadyForConsent
                or PlanConsentPhase.CannotApply
                or PlanConsentPhase.Planning
                or PlanConsentPhase.Starting;
            if (!allowed)
                return;
            _phase = PlanConsentPhase.Stale;
            _staleReason = reason;
            _error = error is null ? null : ApiRedaction.Redact(error);
            notify = true;
        }
        Unsubscribe();
        if (notify)
            Notify();
    }

    internal void RestoreAfterCancel()
    {
        var changed = false;
        var unsubscribe = false;
        lock (_gate)
        {
            if (_phase != PlanConsentPhase.Starting)
                return;
            if (StateChangedLocked())
            {
                _phase = PlanConsentPhase.Stale;
                _staleReason = "state.changed";
                _error = null;
                changed = true;
                unsubscribe = true;
            }
            else
            {
                _phase = Plan.CanApply
                    ? PlanConsentPhase.ReadyForConsent
                    : PlanConsentPhase.CannotApply;
                changed = true;
            }
        }
        if (unsubscribe)
            Unsubscribe();
        if (changed)
            Notify();
    }

    internal void SetFailed(ApiError error)
    {
        var notify = false;
        lock (_gate)
        {
            if (_phase == PlanConsentPhase.Stale)
            {
                if (_error is null)
                {
                    _error = ApiRedaction.Redact(error);
                    notify = true;
                }
            }
            else
            {
                _phase = PlanConsentPhase.Failed;
                _error = ApiRedaction.Redact(error);
                notify = true;
            }
        }
        Unsubscribe();
        if (notify)
            Notify();
    }

    internal void SetRunning(string operationId, bool alreadyRunning)
    {
        var notify = false;
        lock (_gate)
        {
            _operationId = operationId;
            _alreadyRunning = alreadyRunning;
            if (_phase == PlanConsentPhase.Starting)
            {
                _phase = PlanConsentPhase.Running;
                _error = null;
            }
            notify = true;
        }
        Unsubscribe();
        if (notify)
            Notify();
    }

    private bool StateChangedLocked()
    {
        if (_state is null)
            return false;
        var currentStamp = _state.CurrentStamp;
        var currentReset = _state.ResetVersion;
        return (Stamp is null && currentStamp is not null)
            || (Stamp is { } stamp
                && (currentStamp is null || currentStamp.Value != stamp))
            || currentReset != _resetVersion;
    }

    private Dictionary<string, string> PlanDetails() =>
        new(StringComparer.Ordinal)
        {
            ["planId"] = Plan.PlanId,
            ["planHash"] = Plan.PlanHash,
        };

    private ApiException PlanStaleLocked()
    {
        var details = PlanDetails();
        if (!string.IsNullOrWhiteSpace(_staleReason))
            details["reason"] = _staleReason!;
        return new ApiException(new ApiError(
            DesktopErrorCodes.PlanStale,
            "The plan is stale; request a new plan before applying.",
            details));
    }

    private static EffectKind[] Normalize(IEnumerable<EffectKind> kinds) =>
        kinds.Distinct().OrderBy(kind => kind).ToArray();

    private static string Token(EffectKind kind) => kind.ToString().ToLowerInvariant();

    private void Subscribe()
    {
        if (_state is null)
            return;
        lock (_gate)
        {
            if (_subscribed || _disposed)
                return;
            _subscribed = true;
        }
        _state.DomainInvalidated += OnDomainInvalidated;
        _state.CatalogChanged += OnCatalogChanged;
        _state.ResyncRequired += OnResyncRequired;
        _state.StampChanged += OnStampChanged;
    }

    private void Unsubscribe()
    {
        if (_state is null)
            return;
        lock (_gate)
        {
            if (!_subscribed)
                return;
            _subscribed = false;
        }
        _state.DomainInvalidated -= OnDomainInvalidated;
        _state.CatalogChanged -= OnCatalogChanged;
        _state.ResyncRequired -= OnResyncRequired;
        _state.StampChanged -= OnStampChanged;
    }

    private void OnDomainInvalidated(DomainChangedEvent change) => MarkStale("state.changed");

    private void OnCatalogChanged(CatalogChangedEvent catalog) => MarkStale("catalog.changed");

    private void OnResyncRequired(ResyncRequiredEvent resync) => MarkStale("resync.required");

    private void OnStampChanged(StateStamp stamp) => MarkStale("state.changed");

    private void Notify()
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));
        Changed?.Invoke();
    }

    /// <summary>Property change notification forwarded to bindings.</summary>
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
