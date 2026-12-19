using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.Core.Actions;

/// <summary>View model for one single-step mutation that returns a typed value directly instead of
/// starting a hosted operation. It starts awaiting explicit consent for its exact required effect
/// kinds, builds a planless grant only from confirmed required kinds and captures the typed result
/// or refusal. When <see cref="HostEnforcesConsent"/> is false the current API method exposes no
/// consent parameter, so only this desktop action gates the call locally.</summary>
public sealed class SingleStepValueActionViewModel<TResult> : ActionViewModelBase
    where TResult : class
{
    private readonly IReadOnlyList<EffectKind> _requiredGrants;
    private readonly Func<ConsentGrant, CancellationToken, Task<TResult>> _execute;
    private TResult? _result;
    private int _executing;

    /// <summary>Creates a single-step direct-result action.</summary>
    public SingleStepValueActionViewModel(
        IReadOnlyCollection<EffectKind> requiredGrants,
        bool hostEnforcesConsent,
        Func<ConsentGrant, CancellationToken, Task<TResult>> execute)
    {
        ArgumentNullException.ThrowIfNull(requiredGrants);
        ArgumentNullException.ThrowIfNull(execute);
        var normalized = requiredGrants.Distinct().OrderBy(kind => kind).ToArray();
        if (normalized.Length == 0)
        {
            throw new ArgumentException(
                "A single-step action needs at least one required effect kind.",
                nameof(requiredGrants));
        }
        _requiredGrants = normalized;
        _execute = execute;
        HostEnforcesConsent = hostEnforcesConsent;
        UpdateState(DesktopActionPhase.NeedsConsent, null);
    }

    /// <summary>Exact effect kinds the person must confirm; no other kinds are granted.</summary>
    public IReadOnlyList<EffectKind> RequiredGrants => _requiredGrants;

    /// <summary>Whether the host API method itself takes and verifies the constructed consent
    /// grant. False means the API exposes no grant parameter and only this action gates the call.</summary>
    public bool HostEnforcesConsent { get; }

    /// <summary>Whether the action is awaiting explicit consent and can be approved now.</summary>
    public bool CanApprove => !IsDisposed && Phase == DesktopActionPhase.NeedsConsent;

    /// <summary>Typed result of the succeeded mutation, when available.</summary>
    public TResult? Result => _result;

    /// <summary>Validates explicit approval for every required effect kind and runs the mutation.
    /// Refusals are captured in the action state; consent refusals return to awaiting consent
    /// without retrying automatically.</summary>
    public async Task<TResult?> ApproveAsync(
        PlanApproval approval,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ct.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        if (Phase != DesktopActionPhase.NeedsConsent
            || Interlocked.CompareExchange(ref _executing, 1, 0) != 0)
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

            UpdateState(DesktopActionPhase.Executing, null);
            TResult result;
            try
            {
                result = await _execute(grant, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                UpdateState(DesktopActionPhase.NeedsConsent, null);
                throw;
            }
            catch (OperationCanceledException)
            {
                UpdateState(
                    DesktopActionPhase.Failed,
                    ErrorPresenter.Present(new OperationCanceledException()));
                return null;
            }
            catch (ApiException exception)
            {
                var phase = IsConsentRefusal(exception.Error.Code)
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

            _result = result;
            UpdateState(DesktopActionPhase.Succeeded, null);
            return result;
        }
        finally
        {
            Interlocked.Exchange(ref _executing, 0);
        }
    }
}
