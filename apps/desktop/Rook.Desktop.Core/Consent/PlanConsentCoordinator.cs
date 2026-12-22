using Re.Product.Api;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Consent;

/// <summary>Links read-only plans to explicit consent grants. It constructs grants only from the
/// reviewed plan id, hash and exact required effect kinds, refuses apply when the plan cannot apply,
/// is stale or lacks exact approval, and returns to the plan flow on plan/consent refusals without
/// automatically retrying apply.</summary>
public sealed class PlanConsentCoordinator
{
    private readonly ApplicationStateCoordinator? _state;

    /// <summary>Creates a coordinator optionally bound to a state coordinator so reviewed plans
    /// become stale when host state changes.</summary>
    public PlanConsentCoordinator(ApplicationStateCoordinator? state = null)
    {
        _state = state;
    }

    /// <summary>Requests one read-only plan and wraps it in a review bound to the state stamp at
    /// planning time. A state change during planning marks the review stale immediately. When
    /// <paramref name="requirePlanHashAcknowledgement"/> is true the approval must additionally
    /// carry the exact reviewed plan hash.</summary>
    public async Task<PlanReview<TPlan>> ReviewAsync<TPlan>(
        Func<CancellationToken, Task<TPlan>> planAsync,
        CancellationToken ct = default,
        bool requirePlanHashAcknowledgement = false)
        where TPlan : EffectPlanView
    {
        ArgumentNullException.ThrowIfNull(planAsync);
        ct.ThrowIfCancellationRequested();
        var beforeStamp = _state?.CurrentStamp;
        var beforeReset = _state?.ResetVersion ?? 0;
        var plan = await planAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The plan callback returned null.");
        var afterStamp = _state?.CurrentStamp;
        var afterReset = _state?.ResetVersion ?? 0;
        var changed = beforeStamp != afterStamp || beforeReset != afterReset;
        var phase = changed
            ? PlanConsentPhase.Stale
            : plan.CanApply
                ? PlanConsentPhase.ReadyForConsent
                : PlanConsentPhase.CannotApply;
        return new PlanReview<TPlan>(
            plan,
            beforeStamp,
            beforeReset,
            phase,
            changed ? "state.changed" : null,
            _state,
            requirePlanHashAcknowledgement);
    }

    /// <summary>Validates exact approval and plan freshness, constructs the exact consent grant and
    /// invokes the apply callback. A plan/consent refusal marks the review stale and rethrows
    /// without retrying; other refusals mark it failed.</summary>
    public async Task<OperationHandle<TResult>> ApplyAsync<TPlan, TResult>(
        PlanReview<TPlan> review,
        PlanApproval approval,
        Func<TPlan, ConsentGrant, string, CancellationToken, Task<OperationHandle<TResult>>> applyAsync,
        string? idempotencyKey = null,
        CancellationToken ct = default)
        where TPlan : EffectPlanView
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(applyAsync);
        ct.ThrowIfCancellationRequested();

        // The single-use transition revalidates phase, freshness and exact approval under the
        // review lock, so a concurrent apply or a state event cannot slip between validation and
        // Starting. Grants are built solely from the reviewed plan and its exact required kinds.
        var grant = review.BeginApply(approval);
        var key = string.IsNullOrWhiteSpace(idempotencyKey)
            ? review.IdempotencyKey
            : idempotencyKey.Trim();
        OperationHandle<TResult> handle;
        try
        {
            handle = await applyAsync(review.Plan, grant, key, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            review.RestoreAfterCancel();
            throw;
        }
        catch (ApiException exception) when (IsReplanRequired(exception.Error.Code))
        {
            review.MarkStale(exception.Error.Code, exception.Error);
            throw;
        }
        catch (ApiException exception)
        {
            review.SetFailed(exception.Error);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var error = new ApiError(
                ApiErrorCodes.Failed,
                ApiRedaction.RedactText(exception.Message));
            review.SetFailed(error);
            throw;
        }

        review.SetRunning(handle.OperationId, handle.AlreadyRunning);
        return handle;
    }

    /// <summary>Builds a planless single-step grant from exactly the supplied required kinds after
    /// explicit confirmation. Required kinds are deduplicated and sorted; no extras are added.</summary>
    public static ConsentGrant CreateSingleStepGrant(
        IReadOnlyCollection<EffectKind> requiredGrants,
        bool confirmed)
    {
        ArgumentNullException.ThrowIfNull(requiredGrants);
        var required = Normalize(requiredGrants);
        if (required.Length == 0)
            throw new ArgumentException("A single-step grant needs at least one effect kind.", nameof(requiredGrants));
        if (!confirmed)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentRequired,
                "Explicit approval is required for this mutation.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["required"] = string.Join(",", required.Select(Token)),
                }));
        }
        return new ConsentGrant(Granted: required);
    }

    /// <summary>Builds a planless single-step grant only when the approval confirms every required
    /// effect kind. Confirmed extras are ignored and never become part of the grant.</summary>
    public static ConsentGrant CreateSingleStepGrant(
        IReadOnlyCollection<EffectKind> requiredGrants,
        PlanApproval approval)
    {
        ArgumentNullException.ThrowIfNull(requiredGrants);
        ArgumentNullException.ThrowIfNull(approval);
        var required = Normalize(requiredGrants);
        if (required.Length == 0)
            throw new ArgumentException("A single-step grant needs at least one effect kind.", nameof(requiredGrants));
        if (!approval.Confirmed)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentRequired,
                "Explicit approval is required for this mutation.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["required"] = string.Join(",", required.Select(Token)),
                }));
        }
        var confirmed = approval.ConfirmedGrants ?? [];
        var missing = required.Where(kind => !confirmed.Contains(kind)).ToArray();
        if (missing.Length > 0)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentRequired,
                "The approval does not confirm every required effect kind.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["required"] = string.Join(",", required.Select(Token)),
                    ["missing"] = string.Join(",", missing.Select(Token)),
                }));
        }
        return new ConsentGrant(Granted: required);
    }

    private static EffectKind[] Normalize(IEnumerable<EffectKind> kinds) =>
        kinds.Distinct().OrderBy(kind => kind).ToArray();

    private static string Token(EffectKind kind) => kind.ToString().ToLowerInvariant();

    private static bool IsReplanRequired(string code) => code is
        ApiErrorCodes.ConsentRequired
        or ApiErrorCodes.ConsentPlanMismatch
        or ApiErrorCodes.PlanNotApplicable;
}
