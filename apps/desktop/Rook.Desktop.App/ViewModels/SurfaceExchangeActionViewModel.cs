using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One planned, consent-gated surface exchange returning a short-lived direct result.
/// The reviewed plan binds the exact surface, action, inputs, revision and declared effects;
/// only an explicit approval confirming every required effect kind submits it.</summary>
public sealed class SurfaceExchangeActionViewModel : ActionViewModelBase
{
    private readonly ISurfaceExchangeApi _api;
    private readonly SurfaceExchangeRequest _request;
    private readonly CancellationToken _token;
    private SurfaceExchangeResult? _result;
    private int _executing;

    /// <summary>Creates a review action from the host's read-only exchange plan.</summary>
    public SurfaceExchangeActionViewModel(
        ISurfaceExchangeApi api,
        SurfaceExchangeRequest request,
        EffectPlanView plan,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        _api = api;
        _request = request;
        _token = token;
        Plan = plan;
        UpdateState(DesktopActionPhase.NeedsConsent, null);
    }

    /// <summary>Reviewed exact plan produced by the host without invoking the provider.</summary>
    public EffectPlanView Plan { get; }

    /// <summary>Declared effects of the reviewed exchange.</summary>
    public IReadOnlyList<Effect> Effects => Plan.Effects;

    /// <summary>Effect kinds that must be explicitly confirmed before submit.</summary>
    public IReadOnlyList<EffectKind> RequiredGrants => Plan.RequiredGrants;

    /// <summary>Typed refusal that ended the last attempt, if any.</summary>
    public ApiException? Refusal { get; private set; }

    /// <summary>Presented refusal or failure of the last attempt, or null before a failure.</summary>
    public PresentedError? Failure { get; private set; }

    /// <summary>Direct result after a successful submit, or null.</summary>
    public SurfaceExchangeResult? Result => _result;

    /// <summary>Whether the planned exchange can still be approved now.</summary>
    public bool CanApprove => !IsDisposed && Phase == DesktopActionPhase.NeedsConsent && Plan.CanApply;

    /// <summary>Validates explicit confirmation of every required kind and submits the exact
    /// plan-bound grant to the host. Refusals are captured and leave the action failed so the
    /// person closes the review and asks again.</summary>
    public async Task<SurfaceExchangeResult?> ApproveAsync(
        PlanApproval approval,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ct.ThrowIfCancellationRequested();
        _token.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        if (!CanApprove || Interlocked.CompareExchange(ref _executing, 1, 0) != 0)
        {
            var unavailable = new ApiException(new ApiError(
                ApiErrorCodes.PlanNotApplicable,
                "This exchange plan is no longer applicable; review the action again."));
            Refusal = unavailable;
            Failure = ErrorPresenter.Present(unavailable);
            UpdateState(DesktopActionPhase.Failed, Failure);
            return null;
        }

        try
        {
            if (!approval.Confirmed || approval.ConfirmedGrants is not { } confirmed
                || Plan.RequiredGrants.Any(kind => !confirmed.Contains(kind)))
            {
                var required = new ApiException(new ApiError(
                    ApiErrorCodes.ConsentRequired,
                    "Confirm every required effect before applying this exchange."));
                Refusal = required;
                Failure = ErrorPresenter.Present(required);
                UpdateState(DesktopActionPhase.Failed, Failure);
                return null;
            }
            var grant = new ConsentGrant(
                Plan.PlanId,
                Plan.PlanHash,
                Plan.RequiredGrants.Distinct().OrderBy(kind => kind).ToArray());
            UpdateState(DesktopActionPhase.Executing, null);
            SurfaceExchangeResult result;
            try
            {
                result = await _api.SubmitSurfaceExchangeAsync(_request, grant, _token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_token.IsCancellationRequested)
            {
                UpdateState(DesktopActionPhase.NeedsConsent, null);
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                UpdateState(DesktopActionPhase.NeedsConsent, null);
                throw;
            }
            catch (OperationCanceledException exception)
            {
                Refusal = null;
                Failure = ErrorPresenter.Present(exception);
                UpdateState(DesktopActionPhase.Failed, Failure);
                return null;
            }
            catch (ApiException exception)
            {
                Refusal = exception;
                Failure = ErrorPresenter.Present(exception);
                UpdateState(DesktopActionPhase.Failed, Failure);
                return null;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                var presented = ErrorPresenter.Present(exception);
                Failure = presented;
                Refusal = new ApiException(new ApiError(
                    presented.Code,
                    presented.Message,
                    presented.Details,
                    presented.Diagnostics
                        .Select(item => new ApiDiagnostic(
                            item.Code,
                            item.Severity,
                            item.Message,
                            item.Hint,
                            item.Details))
                        .ToArray()));
                UpdateState(DesktopActionPhase.Failed, presented);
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
