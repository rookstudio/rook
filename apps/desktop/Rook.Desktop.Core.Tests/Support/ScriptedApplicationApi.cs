using Re.Application;
using Re.Application.Doctor;
using Re.Accounts;
using Re.Product;
using Re.Product.Api;

namespace Rook.Desktop.Core.Tests.Support;

/// <summary>Minimal hand-written IApplicationApi double for coordinator unit tests. Only the
/// delegates assigned by a test are meaningful; every other API call throws so a test cannot pass
/// by accidentally exercising an unconfigured path.</summary>
internal sealed class ScriptedApplicationApi : IApplicationApi
{
    public Func<StateCursor, StateQuery?, CancellationToken, IAsyncEnumerable<StateEvent>>? WatchState { get; set; }
    public Func<string, long, CancellationToken, IAsyncEnumerable<OperationEvent>>? WatchOperation { get; set; }
    public Func<string, CancellationToken, Task<OperationSummary?>>? GetOperation { get; set; }
    public Func<OperationsQuery, CancellationToken, Task<Page<OperationSummary>>>? QueryOperations { get; set; }
    public Func<string, PromptAnswer, CancellationToken, Task<PromptAnswerResult>>? AnswerPrompt { get; set; }
    public Func<string, CancellationToken, Task<CancelResult>>? CancelOperation { get; set; }
    public Func<string, CancellationToken, Task<object?>>? GetOutcome { get; set; }
    public Func<ModulesQuery, CancellationToken, Task<ModulesPage>>? QueryModules { get; set; }
    public Func<string, CancellationToken, Task<ModuleDetail>>? GetModule { get; set; }
    public Func<ModuleRegistryQuery, CancellationToken, Task<ModuleRegistryPage>>? QueryModuleRegistry { get; set; }
    public Func<OverviewQuery?, CancellationToken, Task<OverviewSnapshot>>? GetOverview { get; set; }
    public Func<string, CancellationToken, Task<GameCard>>? GetGame { get; set; }
    public Func<TargetsQuery, CancellationToken, Task<Page<GameTarget>>>? QueryTargets { get; set; }
    public Func<CheckpointQuery, CancellationToken, Task<Page<GameTargetCheckpoint>>>? QueryCheckpoints { get; set; }
    public Func<ContentProfilesQuery, CancellationToken, Task<Page<ContentProfile>>>? QueryContentProfiles { get; set; }
    public Func<DeploymentQuery, CancellationToken, Task<ContentDeploymentState>>? GetDeploymentState { get; set; }
    public Func<ContentUpdatesQuery, CancellationToken, Task<Page<ContentUpdateStatus>>>? QueryContentUpdates { get; set; }
    public Func<LaunchCommand, CancellationToken, Task<LaunchPlanView>>? PreviewLaunch { get; set; }

    public IAsyncEnumerable<StateEvent> WatchStateAsync(
        StateCursor cursor, StateQuery? filter = null, CancellationToken ct = default) =>
        WatchState?.Invoke(cursor, filter, ct)
        ?? throw new NotSupportedException("WatchStateAsync is not configured.");

    public IAsyncEnumerable<OperationEvent> WatchOperationAsync(
        string operationId, long afterSequence, CancellationToken ct = default) =>
        WatchOperation?.Invoke(operationId, afterSequence, ct)
        ?? throw new NotSupportedException("WatchOperationAsync is not configured.");

    public Task<OperationSummary?> GetOperationAsync(
        string operationId, CancellationToken ct = default) =>
        GetOperation?.Invoke(operationId, ct)
        ?? throw new NotSupportedException("GetOperationAsync is not configured.");

    public Task<Page<OperationSummary>> QueryOperationsAsync(
        OperationsQuery query, CancellationToken ct = default) =>
        QueryOperations?.Invoke(query, ct)
        ?? throw new NotSupportedException("QueryOperationsAsync is not configured.");

    public Task<PromptAnswerResult> AnswerPromptAsync(
        string operationId, PromptAnswer answer, CancellationToken ct = default) =>
        AnswerPrompt?.Invoke(operationId, answer, ct)
        ?? throw new NotSupportedException("AnswerPromptAsync is not configured.");

    public Task<CancelResult> CancelOperationAsync(
        string operationId, CancellationToken ct = default) =>
        CancelOperation?.Invoke(operationId, ct)
        ?? throw new NotSupportedException("CancelOperationAsync is not configured.");

    public async Task<OperationOutcome<T>?> GetOperationOutcomeAsync<T>(
        string operationId, CancellationToken ct = default)
    {
        if (GetOutcome is null)
            return null;
        var value = await GetOutcome(operationId, ct).ConfigureAwait(false);
        return value is null ? null : (OperationOutcome<T>?)value;
    }

    public Task<OverviewSnapshot> GetOverviewAsync(OverviewQuery? query = null, CancellationToken ct = default) =>
        GetOverview?.Invoke(query, ct)
        ?? throw new NotSupportedException("GetOverviewAsync is not configured.");

    public Task<GameCard> GetGameAsync(string gameId, CancellationToken ct = default) =>
        GetGame?.Invoke(gameId, ct)
        ?? throw new NotSupportedException("GetGameAsync is not configured.");

    public Task<DoctorReport> GetDoctorReportAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<GameTarget>> QueryTargetsAsync(TargetsQuery query, CancellationToken ct = default) =>
        QueryTargets?.Invoke(query, ct)
        ?? throw new NotSupportedException("QueryTargetsAsync is not configured.");

    public Task<GameTarget> GetTargetAsync(string gameId, string targetId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanTargetSwitchAsync(string gameId, string targetId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<GameTarget>> SelectTargetAsync(
        TargetSelectCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<GameTarget>> CreateTargetAsync(
        GameTargetCreateCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<GameTarget>> DeleteTargetAsync(
        GameTargetDeleteCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<GameTargetCheckpoint>> QueryCheckpointsAsync(
        CheckpointQuery query, CancellationToken ct = default) =>
        QueryCheckpoints?.Invoke(query, ct)
        ?? throw new NotSupportedException("QueryCheckpointsAsync is not configured.");

    public Task<OperationHandle<GameTargetCheckpoint>> CreateCheckpointAsync(
        CheckpointCreateCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<GameTargetCheckpointRestore>> RestoreCheckpointAsync(
        CheckpointRestoreCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<LaunchPlanView> PreviewLaunchAsync(LaunchCommand command, CancellationToken ct = default) =>
        PreviewLaunch?.Invoke(command, ct)
        ?? throw new NotSupportedException("PreviewLaunchAsync is not configured.");

    public Task<OperationHandle<LaunchOutcome>> LaunchAsync(
        LaunchCommand command, ConsentGrant consent, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<ContentProfile>> QueryContentProfilesAsync(
        ContentProfilesQuery query, CancellationToken ct = default) =>
        QueryContentProfiles?.Invoke(query, ct)
        ?? throw new NotSupportedException("QueryContentProfilesAsync is not configured.");

    public Task<ContentProfile> GetContentProfileAsync(
        string gameId, string instanceId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<ContentPackage>> SearchContentAsync(
        ContentSearchQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentPlanView> PlanContentAsync(
        ContentPlanCommand command, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentApplyOutcome>> ApplyContentAsync(
        ContentApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentProfile> SetContentEnabledAsync(ContentToggleCommand command, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentProfile> ReorderContentAsync(ContentOrderCommand command, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentProfile> SortContentAsync(ContentSortCommand command, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentDeploymentState> GetDeploymentStateAsync(
        DeploymentQuery query, CancellationToken ct = default) =>
        GetDeploymentState?.Invoke(query, ct)
        ?? throw new NotSupportedException("GetDeploymentStateAsync is not configured.");

    public Task<ContentDeploymentPlanView> PlanDeploymentAsync(
        DeploymentQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentDeploymentResult>> ApplyDeploymentAsync(
        DeploymentApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<LauncherContentDeploymentVerification> VerifyDeploymentAsync(
        DeploymentQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentDeploymentIngestResult>> IngestDeploymentAsync(
        DeploymentIngestCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanDeploymentPurgeAsync(
        DeploymentPurgePlanQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentDeploymentResult>> PurgeDeploymentAsync(
        DeploymentPurgeCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<ContentPackGeneration>> QueryPackGenerationsAsync(
        PackQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentPackCheck> CheckPackAsync(PackCheckQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanPackApplyAsync(PackApplyPlanQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentPackResult>> ApplyPackAsync(
        PackApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentPackResult>> PinPackAsync(
        PackPinCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanPackRollbackAsync(PackRollbackPlanQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentPackResult>> RollbackPackAsync(
        PackRollbackCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<ContentUpdateStatus>> QueryContentUpdatesAsync(
        ContentUpdatesQuery query, CancellationToken ct = default) =>
        QueryContentUpdates?.Invoke(query, ct)
        ?? throw new NotSupportedException("QueryContentUpdatesAsync is not configured.");

    public Task<EffectPlanView> PlanContentUpdateCheckAsync(
        ContentUpdateCheckQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentUpdateCheckOutcome>> CheckContentUpdateAsync(
        ContentUpdateCheckCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentUpdatePolicy> SetContentUpdatePolicyAsync(
        ContentUpdatePolicyCommand command, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanContentUpdateAsync(ContentUpdatePlanQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentUpdateResult>> ApplyContentUpdateAsync(
        ContentUpdateApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<AccountsState> QueryAccountsAsync(AccountsQuery? query = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<AccountBinding>> QueryAccountBindingsAsync(
        string? consumerId = null, PageRequest? page = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<AccountBinding> SetAccountBindingAsync(
        string consumerId, string accountId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<AccountLoginOutcome>> StartLoginAsync(
        AccountLoginCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<AccountRefreshOutcome>> RefreshAccountAsync(
        string accountId, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<AccountRemoveOutcome>> RemoveAccountAsync(
        string accountId, ConsentGrant consent, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<SettingsSnapshot> GetSettingsAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<SettingView> GetSettingAsync(string key, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<SettingView> SetSettingAsync(string key, string value, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<LocalIdentity?> GetLocalIdentityAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<LocalIdentity> RenameLocalIdentityAsync(string displayName, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ModulesPage> QueryModulesAsync(
        ModulesQuery? query = null, CancellationToken ct = default) =>
        QueryModules?.Invoke(query ?? new ModulesQuery(), ct)
        ?? throw new NotSupportedException("QueryModulesAsync is not configured.");

    public Task<ModuleDetail> GetModuleAsync(string moduleId, CancellationToken ct = default) =>
        GetModule?.Invoke(moduleId, ct)
        ?? throw new NotSupportedException("GetModuleAsync is not configured.");

    public Task<ModuleRegistryPage> QueryModuleRegistryAsync(
        ModuleRegistryQuery? query = null, CancellationToken ct = default) =>
        QueryModuleRegistry?.Invoke(query ?? new ModuleRegistryQuery(), ct)
        ?? throw new NotSupportedException("QueryModuleRegistryAsync is not configured.");
}
