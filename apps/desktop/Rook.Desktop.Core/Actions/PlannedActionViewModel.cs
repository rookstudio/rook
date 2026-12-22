using Re.Application;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Actions;

/// <summary>Stateful plan-first action view model: it requests a read-only plan through
/// <see cref="PlanConsentCoordinator"/>, exposes the reviewed effects, required grants, diagnostics
/// and staleness, validates exact approval on apply and tracks the resulting host operation on the
/// shared board. A stale plan or a host consent/plan refusal requires an explicit new plan; apply is
/// never retried automatically.</summary>
public sealed class PlannedActionViewModel<TPlan, TResult> : OperationActionViewModel<TResult>
    where TPlan : EffectPlanView
{
    private readonly PlanConsentCoordinator _consent;
    private readonly Func<CancellationToken, Task<TPlan>> _planAsync;
    private readonly Func<TPlan, ConsentGrant, string, CancellationToken, Task<OperationHandle<TResult>>> _applyAsync;
    private readonly bool _requirePlanHashAcknowledgement;
    private readonly object _gate = new();
    private PlanReview<TPlan>? _review;
    private CancellationTokenSource? _planCts;
    private long _planGeneration;
    private int _applying;

    /// <summary>Creates a plan-first action over the shared consent coordinator and operation
    /// board. The plan callback returns the host's read-only preflight; the apply callback re-runs
    /// the effectful host call with the exact constructed grant and this action's stable
    /// idempotency key, reused across explicit re-plans and retries of the same logical action.
    /// Dangerous unsandboxed plans additionally require explicit acknowledgement of the exact
    /// reviewed plan hash; that requirement is enforced by the consent coordinator.</summary>
    public PlannedActionViewModel(
        PlanConsentCoordinator consent,
        OperationBoard board,
        Func<CancellationToken, Task<TPlan>> planAsync,
        Func<TPlan, ConsentGrant, string, CancellationToken, Task<OperationHandle<TResult>>> applyAsync,
        bool requirePlanHashAcknowledgement = false)
        : base(board)
    {
        ArgumentNullException.ThrowIfNull(consent);
        ArgumentNullException.ThrowIfNull(planAsync);
        ArgumentNullException.ThrowIfNull(applyAsync);
        _consent = consent;
        _planAsync = planAsync;
        _applyAsync = applyAsync;
        _requirePlanHashAcknowledgement = requirePlanHashAcknowledgement
            || typeof(TPlan) == typeof(ModuleUnsandboxedPlanView);
        IdempotencyKey = "act_" + Guid.NewGuid().ToString("n");
    }

    /// <summary>Whether applying this plan requires explicit acknowledgement of the exact
    /// reviewed <see cref="EffectPlanView.PlanHash"/>.</summary>
    public bool RequiresPlanHashAcknowledgement => _requirePlanHashAcknowledgement;

    /// <summary>Stable idempotency key for this logical action, reused across explicit re-plans
    /// and retries so an ambiguous transport failure cannot start a duplicate host operation.</summary>
    public string IdempotencyKey { get; }

    /// <summary>The currently reviewed plan, or null before planning or after re-planning.</summary>
    public TPlan? Plan
    {
        get { lock (_gate) return _review?.Plan; }
    }

    /// <summary>Current plan review object, or null when no plan is held.</summary>
    public PlanReview<TPlan>? Review
    {
        get { lock (_gate) return _review; }
    }

    /// <summary>Declared effects of the reviewed plan.</summary>
    public IReadOnlyList<Effect> Effects => Review?.Effects ?? [];

    /// <summary>Effect kinds that must be explicitly confirmed before apply.</summary>
    public IReadOnlyList<EffectKind> RequiredGrants => Review?.RequiredGrants ?? [];

    /// <summary>Structured diagnostics produced by the reviewed plan.</summary>
    public IReadOnlyList<ApiDiagnostic> PlanDiagnostics => Review?.Diagnostics ?? [];

    /// <summary>State stamp captured when the reviewed plan was requested.</summary>
    public StateStamp? PlanStamp => Review?.Stamp;

    /// <summary>Stable reason token when the plan is stale.</summary>
    public string? StaleReason => Review?.StaleReason;

    /// <summary>Whether the action can request a new plan now.</summary>
    public bool CanPlan
    {
        get
        {
            if (IsDisposed || IsBusy)
                return false;
            if (Phase is DesktopActionPhase.Running
                or DesktopActionPhase.Succeeded
                or DesktopActionPhase.Canceled
                || Operation is { IsLive: true })
            {
                return false;
            }
            lock (_gate)
                return _applying == 0 && _planCts is null;
        }
    }

    /// <summary>Whether the reviewed plan is applicable and exact approval can be applied now.</summary>
    public bool CanApply
    {
        get
        {
            if (IsDisposed || Phase != DesktopActionPhase.NeedsConsent)
                return false;
            return Review is { CanApply: true };
        }
    }

    /// <summary>Requests a fresh read-only plan. Any previous reviewed plan is disposed and the
    /// state stamp is captured through the consent coordinator. Plan failures and state changes
    /// during planning are reflected in the action state; cancellation propagates to the caller.</summary>
    public async Task<PlanReview<TPlan>?> PlanAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        PlanReview<TPlan>? previous;
        CancellationTokenSource cts;
        long generation;
        lock (_gate)
        {
            if (IsBusy || _planCts is not null)
                throw new InvalidOperationException("The action is already planning.");
            if (_applying != 0 || Phase is DesktopActionPhase.Running
                or DesktopActionPhase.Succeeded
                or DesktopActionPhase.Canceled
                || Operation is { IsLive: true })
            {
                throw new InvalidOperationException(
                    "The action already started an operation and cannot be planned again.");
            }
            previous = _review;
            _review = null;
            cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _planCts = cts;
            _planGeneration++;
            generation = _planGeneration;
        }
        if (previous is not null)
        {
            previous.Changed -= OnReviewChanged;
            previous.Dispose();
        }
        ResetOperationState();
        UpdateState(DesktopActionPhase.Planning, null);

        try
        {
            var review = await _consent.ReviewAsync(
                _planAsync,
                cts.Token,
                _requirePlanHashAcknowledgement).ConfigureAwait(false);
            bool current;
            lock (_gate)
            {
                current = !IsDisposed && generation == _planGeneration;
                if (current)
                    _review = review;
            }
            if (!current)
            {
                review.Dispose();
                return null;
            }
            review.Changed += OnReviewChanged;
            SyncFromReview(review);
            return review;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (IsCurrentPlan(generation))
                UpdateState(DesktopActionPhase.Idle, null);
            throw;
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentPlan(generation))
            {
                UpdateState(
                    DesktopActionPhase.Failed,
                    ErrorPresenter.Present(new OperationCanceledException()));
            }
            return null;
        }
        catch (ApiException exception)
        {
            if (IsCurrentPlan(generation))
                UpdateState(DesktopActionPhase.Failed, ErrorPresenter.Present(exception.Error));
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (IsCurrentPlan(generation))
                UpdateState(DesktopActionPhase.Failed, ErrorPresenter.Present(exception));
            return null;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_planCts, cts))
                    _planCts = null;
            }
            cts.Dispose();
        }
    }

    /// <summary>Applies the reviewed plan after validating exact approval and plan freshness,
    /// tracks the returned host operation on the shared board and observes its terminal outcome.
    /// Refusals, stale plans, invalidation and refusal codes are captured in the action state;
    /// apply is never retried automatically.</summary>
    public async Task<OperationSession?> ApplyAsync(
        PlanApproval approval,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ct.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        PlanReview<TPlan>? review;
        lock (_gate)
            review = _review;
        if (review is null)
        {
            UpdateState(
                DesktopActionPhase.Stale,
                ErrorPresenter.Present(new ApiError(
                    DesktopErrorCodes.PlanStale,
                    "Plan the action before applying it.")));
            return null;
        }
        if (Phase is DesktopActionPhase.Running
            or DesktopActionPhase.Succeeded
            or DesktopActionPhase.Canceled
            || HasOperationState)
        {
            SetError(ErrorPresenter.Present(new ApiError(
                DesktopErrorCodes.PlanAlreadyApplied,
                "The reviewed plan was already handed to an apply call; re-plan before applying again.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["planId"] = review.Plan.PlanId,
                    ["planHash"] = review.Plan.PlanHash,
                })));
            return null;
        }
        if (Interlocked.Exchange(ref _applying, 1) != 0)
        {
            SetError(ErrorPresenter.Present(new ApiError(
                DesktopErrorCodes.PlanAlreadyApplied,
                "An apply call for this action is already in progress.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["planId"] = review.Plan.PlanId,
                    ["planHash"] = review.Plan.PlanHash,
                })));
            return null;
        }

        try
        {
            OperationBoardReservation? reservation = null;
            try
            {
                try
                {
                    reservation = Board.ReserveOperationSlot();
                }
                catch (ApiException exception)
                {
                    UpdateState(
                        PhaseAfterRefusal(review, exception.Error.Code),
                        ErrorPresenter.Present(exception.Error));
                    return null;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    UpdateState(
                        DesktopActionPhase.Failed,
                        ErrorPresenter.Present(exception));
                    return null;
                }

                UpdateState(DesktopActionPhase.Executing, null);
                OperationHandle<TResult> handle;
                try
                {
                    handle = await _consent.ApplyAsync(
                            review,
                            approval,
                            _applyAsync,
                            idempotencyKey: IdempotencyKey,
                            ct)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    SyncFromReview(review);
                    throw;
                }
                catch (ApiException exception)
                {
                    UpdateState(
                        PhaseAfterRefusal(review, exception.Error.Code),
                        ErrorPresenter.Present(exception.Error));
                    return null;
                }
                catch (OperationCanceledException)
                {
                    UpdateState(
                        DesktopActionPhase.Failed,
                        ErrorPresenter.Present(new OperationCanceledException()));
                    return null;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    UpdateState(DesktopActionPhase.Failed, ErrorPresenter.Present(exception));
                    return null;
                }

                SetPendingOperationId(handle.OperationId);
                OperationSession session;
                try
                {
                    session = await Board.TrackReservedAsync(
                            handle,
                            IdempotencyKey,
                            reservation,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    UpdateState(
                        DesktopActionPhase.Failed,
                        ErrorPresenter.Present(new ApiError(
                            DesktopErrorCodes.ActionTrackingFailed,
                            "The operation started but could not be attached to the desktop board.",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["operationId"] = handle.OperationId,
                                ["reason"] = ApiRedaction.RedactText(exception.Message),
                            })));
                    return null;
                }
                catch (OperationCanceledException)
                {
                    UpdateState(
                        DesktopActionPhase.Failed,
                        ErrorPresenter.Present(new ApiError(
                            DesktopErrorCodes.ActionTrackingFailed,
                            "The operation started but attachment to the desktop board was canceled.",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["operationId"] = handle.OperationId,
                            })));
                    return null;
                }

                if (!AttachSession(session))
                    return null;
                return session;
            }
            finally
            {
                reservation?.Dispose();
            }
        }
        finally
        {
            Interlocked.Exchange(ref _applying, 0);
        }
    }

    /// <inheritdoc />
    protected override void DisposeCore()
    {
        PlanReview<TPlan>? review;
        CancellationTokenSource? planCts;
        lock (_gate)
        {
            review = _review;
            _review = null;
            planCts = _planCts;
            _planCts = null;
            _planGeneration++;
        }
        planCts.CancelSafely();
        if (review is not null)
        {
            review.Changed -= OnReviewChanged;
            review.Dispose();
        }
        base.DisposeCore();
    }

    private bool IsCurrentPlan(long generation)
    {
        if (IsDisposed)
            return false;
        lock (_gate)
            return generation == _planGeneration;
    }

    private void OnReviewChanged() => SyncFromReview(Review);

    private void SyncFromReview(PlanReview<TPlan>? review)
    {
        if (review is null || IsDisposed || HasTerminalOperation)
            return;
        switch (review.Phase)
        {
            case PlanConsentPhase.Planning:
                UpdateState(DesktopActionPhase.Planning, null);
                break;
            case PlanConsentPhase.ReadyForConsent:
                UpdateState(DesktopActionPhase.NeedsConsent, null);
                break;
            case PlanConsentPhase.CannotApply:
                UpdateState(DesktopActionPhase.Blocked, null);
                break;
            case PlanConsentPhase.Stale:
                UpdateState(DesktopActionPhase.Stale, StaleError(review));
                break;
            case PlanConsentPhase.Starting:
                UpdateState(DesktopActionPhase.Executing, null);
                break;
            case PlanConsentPhase.Running:
                UpdateState(DesktopActionPhase.Running, null);
                break;
            case PlanConsentPhase.Failed:
                UpdateState(DesktopActionPhase.Failed, ErrorPresenter.Present(
                    review.Error ?? new ApiError(
                        ApiErrorCodes.Failed,
                        "The reviewed plan could not be applied.")));
                break;
            case PlanConsentPhase.Idle:
                UpdateState(DesktopActionPhase.Idle, null);
                break;
        }
    }

    private static DesktopActionPhase PhaseAfterRefusal(
        PlanReview<TPlan> review,
        string code)
    {
        switch (review.Phase)
        {
            case PlanConsentPhase.Stale:
                return DesktopActionPhase.Stale;
            case PlanConsentPhase.Failed:
                return DesktopActionPhase.Failed;
            case PlanConsentPhase.ReadyForConsent:
                return DesktopActionPhase.NeedsConsent;
            case PlanConsentPhase.CannotApply:
                return DesktopActionPhase.Blocked;
            case PlanConsentPhase.Starting:
            case PlanConsentPhase.Running:
                return IsConsentRefusal(code)
                    ? DesktopActionPhase.Stale
                    : DesktopActionPhase.Failed;
            default:
                return DesktopActionPhase.Failed;
        }
    }

    private static PresentedError StaleError(PlanReview<TPlan> review)
    {
        if (review.Error is { } error)
            return ErrorPresenter.Present(error);
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["planId"] = review.Plan.PlanId,
            ["planHash"] = review.Plan.PlanHash,
        };
        if (!string.IsNullOrWhiteSpace(review.StaleReason))
            details["reason"] = review.StaleReason!;
        return ErrorPresenter.Present(new ApiError(
            DesktopErrorCodes.PlanStale,
            "The plan is stale; request a new plan before applying.",
            details));
    }
}
