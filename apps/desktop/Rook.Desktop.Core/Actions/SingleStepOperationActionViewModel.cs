using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.Core.Actions;

/// <summary>View model for one single-step mutation whose effect runs as a hosted operation. The
/// action starts awaiting explicit consent with its exact required effect kinds, builds a planless
/// grant only from confirmed required kinds, reserves board capacity before starting the host
/// operation and observes its prompts, progress, cancellation and terminal outcome. The stable
/// idempotency key is reused by an explicit <see cref="RetryAsync"/> after a failed start. When
/// <see cref="HostEnforcesConsent"/> is false the current API method exposes no consent parameter,
/// so only this desktop action gates the call locally.</summary>
public sealed class SingleStepOperationActionViewModel<TResult> : OperationActionViewModel<TResult>
{
    private readonly IReadOnlyList<EffectKind> _requiredGrants;
    private readonly Func<ConsentGrant, string, CancellationToken, Task<OperationHandle<TResult>>> _start;
    private readonly object _gate = new();
    private OperationRequest<TResult>? _request;
    private int _starting;

    /// <summary>Creates a single-step operation action over the shared operation board.</summary>
    public SingleStepOperationActionViewModel(
        OperationBoard board,
        IReadOnlyCollection<EffectKind> requiredGrants,
        bool hostEnforcesConsent,
        Func<ConsentGrant, string, CancellationToken, Task<OperationHandle<TResult>>> start)
        : base(board)
    {
        ArgumentNullException.ThrowIfNull(requiredGrants);
        ArgumentNullException.ThrowIfNull(start);
        var normalized = requiredGrants.Distinct().OrderBy(kind => kind).ToArray();
        if (normalized.Length == 0)
        {
            throw new ArgumentException(
                "A single-step action needs at least one required effect kind.",
                nameof(requiredGrants));
        }
        _requiredGrants = normalized;
        _start = start;
        HostEnforcesConsent = hostEnforcesConsent;
        IdempotencyKey = "act_" + Guid.NewGuid().ToString("n");
        UpdateState(DesktopActionPhase.NeedsConsent, null);
    }

    /// <summary>Exact effect kinds the person must confirm; no other kinds are granted.</summary>
    public IReadOnlyList<EffectKind> RequiredGrants => _requiredGrants;

    /// <summary>Whether the host API method itself takes and verifies the constructed consent
    /// grant. False means the API exposes no grant parameter and only this action gates the call.</summary>
    public bool HostEnforcesConsent { get; }

    /// <summary>Stable idempotency key reused across an explicit retry of this logical action.</summary>
    public string IdempotencyKey { get; }

    /// <summary>Whether the action is awaiting explicit consent and can be approved now.</summary>
    public bool CanApprove => !IsDisposed && Phase == DesktopActionPhase.NeedsConsent;

    /// <summary>Whether an explicit retry can reuse the previously approved request key after a
    /// failed start or tracking step.</summary>
    public bool CanRetry
    {
        get
        {
            if (IsDisposed || Phase != DesktopActionPhase.Failed)
                return false;
            lock (_gate)
                return _request is not null;
        }
    }

    /// <summary>Validates explicit approval for every required effect kind, starts the hosted
    /// operation once and tracks it on the shared board. Capacity is reserved before host work.
    /// A start refusal is captured in the action state; consent refusals return the action to
    /// awaiting consent without retrying.</summary>
    public async Task<OperationSession?> ApproveAsync(
        PlanApproval approval,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ct.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        if (Phase != DesktopActionPhase.NeedsConsent
            || Interlocked.CompareExchange(ref _starting, 1, 0) != 0)
        {
            SetError(ErrorPresenter.Present(new ApiError(
                DesktopErrorCodes.ActionNotReady,
                "The single-step action is not awaiting consent.")));
            return null;
        }

        try
        {
            ConsentGrant grant;
            try
            {
                grant = PlanConsentCoordinator.CreateSingleStepGrant(_requiredGrants, approval);
            }
            catch (ApiException exception)
            {
                SetError(ErrorPresenter.Present(exception.Error));
                return null;
            }

            OperationRequest<TResult> request;
            lock (_gate)
            {
                _request ??= new OperationRequest<TResult>(
                    (key, token) => _start(grant, key, token),
                    IdempotencyKey);
                request = _request;
            }
            return await ExecuteStartAsync(request, ct).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _starting, 0);
        }
    }

    /// <summary>Explicitly retries a failed start or tracking step using the same stable
    /// idempotency key and previously validated grant. An ambiguous transport failure therefore
    /// joins the host's existing operation instead of starting a duplicate one.</summary>
    public async Task<OperationSession?> RetryAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        OperationRequest<TResult>? request;
        lock (_gate)
            request = _request;
        if (request is null
            || Phase != DesktopActionPhase.Failed
            || Interlocked.CompareExchange(ref _starting, 1, 0) != 0)
        {
            SetError(ErrorPresenter.Present(new ApiError(
                DesktopErrorCodes.ActionNotReady,
                "The single-step action has no failed start to retry.")));
            return null;
        }

        try
        {
            return await ExecuteStartAsync(request, ct).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _starting, 0);
        }
    }

    /// <inheritdoc />
    protected override void DisposeCore()
    {
        lock (_gate)
            _request = null;
        base.DisposeCore();
    }

    private async Task<OperationSession?> ExecuteStartAsync(
        OperationRequest<TResult> request,
        CancellationToken ct)
    {
        var priorPhase = Phase;
        var priorError = Error;
        OperationBoardReservation reservation;
        try
        {
            reservation = Board.ReserveOperationSlot();
        }
        catch (ApiException exception)
        {
            var phase = IsReapprovalRequired(exception.Error.Code)
                ? DesktopActionPhase.NeedsConsent
                : DesktopActionPhase.Failed;
            UpdateState(phase, ErrorPresenter.Present(exception.Error));
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            UpdateState(DesktopActionPhase.Failed, ErrorPresenter.Present(exception));
            return null;
        }

        try
        {
            UpdateState(DesktopActionPhase.Executing, null);
            OperationHandle<TResult> handle;
            try
            {
                handle = await request.StartAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                UpdateState(priorPhase, priorError);
                throw;
            }
            catch (ApiException exception)
            {
                var phase = IsReapprovalRequired(exception.Error.Code)
                    ? DesktopActionPhase.NeedsConsent
                    : DesktopActionPhase.Failed;
                UpdateState(phase, ErrorPresenter.Present(exception.Error));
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
            reservation.Dispose();
        }
    }

    private static bool IsReapprovalRequired(string code) =>
        IsConsentRefusal(code) || code == DesktopErrorCodes.OperationTrackLimit;
}
