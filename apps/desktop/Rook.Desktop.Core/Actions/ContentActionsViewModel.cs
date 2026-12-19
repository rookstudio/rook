using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.Core.Actions;

/// <summary>Typed effectful content journeys over the application API: content resolve/apply and
/// edits, deployment apply/ingest/purge, pack apply/pin/rollback and content update check/apply
/// plus durable update policy. Factories own command snapshots and grants are always built by the
/// action from exact confirmed effects.</summary>
public sealed class ContentActionsViewModel
{
    private readonly IApplicationApi _api;
    private readonly PlanConsentCoordinator _consent;
    private readonly OperationBoard _board;

    /// <summary>Creates the content action surface over the shared API, consent coordinator and
    /// operation board.</summary>
    public ContentActionsViewModel(
        IApplicationApi api,
        PlanConsentCoordinator consent,
        OperationBoard board)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(consent);
        ArgumentNullException.ThrowIfNull(board);
        _api = api;
        _consent = consent;
        _board = board;
    }

    /// <summary>Creates a plan-first content resolve and apply action.</summary>
    public PlannedActionViewModel<ContentPlanView, ContentApplyOutcome> CreateApplyContent(
        ContentPlanCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Selections is null)
            throw new ArgumentException("Content selections are required.", nameof(command));
        var selections = command.Selections.ToArray();
        var planCommand = command with { Selections = selections };
        return new PlannedActionViewModel<ContentPlanView, ContentApplyOutcome>(
            _consent,
            _board,
            ct => _api.PlanContentAsync(planCommand, ct),
            (plan, grant, key, ct) => _api.ApplyContentAsync(
                new ContentApplyCommand(
                    plan.InstanceId,
                    selections,
                    grant,
                    plan.GameId,
                    planCommand.Policy),
                key,
                ct));
    }

    /// <summary>Creates a single-step enable/disable content action with a write grant.</summary>
    public SingleStepValueActionViewModel<ContentProfile> CreateToggleContent(
        string instanceId,
        IReadOnlyList<string> entryIds,
        bool enabled,
        string? gameId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(entryIds);
        var ids = entryIds.ToArray();
        return new SingleStepValueActionViewModel<ContentProfile>(
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, ct) => _api.SetContentEnabledAsync(
                new ContentToggleCommand(instanceId, ids, enabled, grant, gameId),
                ct));
    }

    /// <summary>Creates a single-step content reorder action with a write grant.</summary>
    public SingleStepValueActionViewModel<ContentProfile> CreateReorderContent(
        string instanceId,
        IReadOnlyList<string> entryIds,
        string? gameId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(entryIds);
        var ids = entryIds.ToArray();
        return new SingleStepValueActionViewModel<ContentProfile>(
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, ct) => _api.ReorderContentAsync(
                new ContentOrderCommand(instanceId, ids, grant, gameId),
                ct));
    }

    /// <summary>Creates a single-step game-computed content sort action with a write grant.</summary>
    public SingleStepValueActionViewModel<ContentProfile> CreateSortContent(
        string instanceId,
        string? gameId = null,
        bool force = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        return new SingleStepValueActionViewModel<ContentProfile>(
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, ct) => _api.SortContentAsync(
                new ContentSortCommand(instanceId, grant, gameId, force),
                ct));
    }

    /// <summary>Creates a plan-first deployment apply action.</summary>
    public PlannedActionViewModel<ContentDeploymentPlanView, ContentDeploymentResult> CreateApplyDeployment(
        DeploymentQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new PlannedActionViewModel<ContentDeploymentPlanView, ContentDeploymentResult>(
            _consent,
            _board,
            ct => _api.PlanDeploymentAsync(query, ct),
            (plan, grant, key, ct) => _api.ApplyDeploymentAsync(
                new DeploymentApplyCommand(plan.InstanceId, grant, plan.GameId, plan.Method),
                key,
                ct));
    }

    /// <summary>Creates a plan-first deployment purge action. The force mode is bound into both the
    /// reviewed plan and the applied command.</summary>
    public PlannedActionViewModel<EffectPlanView, ContentDeploymentResult> CreatePurgeDeployment(
        DeploymentPurgePlanQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new PlannedActionViewModel<EffectPlanView, ContentDeploymentResult>(
            _consent,
            _board,
            ct => _api.PlanDeploymentPurgeAsync(query, ct),
            (_, grant, key, ct) => _api.PurgeDeploymentAsync(
                new DeploymentPurgeCommand(query.InstanceId, grant, query.GameId, query.Force),
                key,
                ct));
    }

    /// <summary>Creates a single-step deployment adoption/ingest action with a write grant.</summary>
    public SingleStepOperationActionViewModel<ContentDeploymentIngestResult> CreateIngestDeployment(
        string instanceId,
        string? gameId = null,
        IReadOnlyList<ContentDeploymentIngestTarget>? targets = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        var capturedTargets = targets?.ToArray();
        return new SingleStepOperationActionViewModel<ContentDeploymentIngestResult>(
            _board,
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, key, ct) => _api.IngestDeploymentAsync(
                new DeploymentIngestCommand(instanceId, grant, gameId, capturedTargets),
                key,
                ct));
    }

    /// <summary>Creates a plan-first content pack apply action.</summary>
    public PlannedActionViewModel<EffectPlanView, ContentPackResult> CreateApplyPack(
        PackApplyPlanQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new PlannedActionViewModel<EffectPlanView, ContentPackResult>(
            _consent,
            _board,
            ct => _api.PlanPackApplyAsync(query, ct),
            (_, grant, key, ct) => _api.ApplyPackAsync(
                new PackApplyCommand(
                    query.GameId,
                    query.InstanceId,
                    query.PackId,
                    grant,
                    query.Generation,
                    query.AllowNetwork),
                key,
                ct));
    }

    /// <summary>Creates a single-step pack pin/unpin action with a write grant.</summary>
    public SingleStepOperationActionViewModel<ContentPackResult> CreatePinPack(
        string? gameId,
        string? instanceId,
        string packId,
        bool pinned)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packId);
        return new SingleStepOperationActionViewModel<ContentPackResult>(
            _board,
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, key, ct) => _api.PinPackAsync(
                new PackPinCommand(gameId, instanceId, packId, pinned, grant),
                key,
                ct));
    }

    /// <summary>Creates a plan-first content pack rollback action.</summary>
    public PlannedActionViewModel<EffectPlanView, ContentPackResult> CreateRollbackPack(
        PackRollbackPlanQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new PlannedActionViewModel<EffectPlanView, ContentPackResult>(
            _consent,
            _board,
            ct => _api.PlanPackRollbackAsync(query, ct),
            (_, grant, key, ct) => _api.RollbackPackAsync(
                new PackRollbackCommand(
                    query.GameId,
                    query.InstanceId,
                    query.PackId,
                    grant,
                    query.Generation),
                key,
                ct));
    }

    /// <summary>Creates a plan-first explicit content update check action.</summary>
    public PlannedActionViewModel<EffectPlanView, ContentUpdateCheckOutcome> CreateCheckContentUpdate(
        ContentUpdateCheckQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new PlannedActionViewModel<EffectPlanView, ContentUpdateCheckOutcome>(
            _consent,
            _board,
            ct => _api.PlanContentUpdateCheckAsync(query, ct),
            (_, grant, key, ct) => _api.CheckContentUpdateAsync(
                new ContentUpdateCheckCommand(query.GameId, query.InstanceId, grant),
                key,
                ct));
    }

    /// <summary>Creates a plan-first managed content update apply action.</summary>
    public PlannedActionViewModel<EffectPlanView, ContentUpdateResult> CreateApplyContentUpdate(
        ContentUpdatePlanQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new PlannedActionViewModel<EffectPlanView, ContentUpdateResult>(
            _consent,
            _board,
            ct => _api.PlanContentUpdateAsync(query, ct),
            (_, grant, key, ct) => _api.ApplyContentUpdateAsync(
                new ContentUpdateApplyCommand(query.GameId, query.InstanceId, grant),
                key,
                ct));
    }

    /// <summary>Creates a single-step durable content update policy action with a write grant that
    /// the host API validates through <c>SetContentUpdatePolicyAsync</c>.</summary>
    public SingleStepValueActionViewModel<ContentUpdatePolicy> CreateSetContentUpdatePolicy(
        string gameId,
        ContentUpdatePolicy policy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(policy);
        return new SingleStepValueActionViewModel<ContentUpdatePolicy>(
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, ct) => _api.SetContentUpdatePolicyAsync(
                new ContentUpdatePolicyCommand(gameId, policy, grant),
                ct));
    }
}
