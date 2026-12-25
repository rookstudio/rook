using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Product;
using Re.Product.Api;

namespace Rook.Desktop.Core.Tests.Support;

/// <summary>Minimal hand-written IApplicationApi double for coordinator unit tests. Only the
/// delegates assigned by a test are meaningful; every other API call throws so a test cannot pass
/// by accidentally exercising an unconfigured path.</summary>
internal sealed class ScriptedApplicationApi : IApplicationApi, ISurfaceInstallApi, ISurfaceFormApi, ISurfaceExchangeApi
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
    public Func<bool, CancellationToken, Task<ApplicationInstallTriggerSnapshot>>? QueryApplicationInstallTriggers { get; set; }
    public Func<SurfaceInstallRequest, CancellationToken, Task<EffectPlanView>>? PlanSurfaceInstall { get; set; }
    public Func<SurfaceInstallRequest, ConsentGrant, string?, CancellationToken, Task<OperationHandle<bool>>>? InstallSurfacePackage { get; set; }
    public Func<SurfaceFormRequest, CancellationToken, Task<EffectPlanView>>? PlanSurfaceForm { get; set; }
    public Func<SurfaceFormRequest, ConsentGrant, string?, CancellationToken, Task<OperationHandle<bool>>>? SubmitSurfaceForm { get; set; }
    public Func<SurfaceExchangeRequest, CancellationToken, Task<SurfaceExchangeResult>>? ExchangeSurface { get; set; }
    public Func<SurfaceExchangeRequest, CancellationToken, Task<EffectPlanView>>? PlanSurfaceExchange { get; set; }
    public Func<SurfaceExchangeRequest, ConsentGrant, CancellationToken, Task<SurfaceExchangeResult>>? SubmitSurfaceExchange { get; set; }
    public Func<ModuleInstallRequest, CancellationToken, Task<ModuleInstallPlanView>>? PlanModuleInstall { get; set; }
    public Func<ModuleInstallRequest, ConsentGrant, string?, CancellationToken, Task<OperationHandle<ModuleInstallOutcome>>>? InstallModule { get; set; }
    public Func<string, CancellationToken, Task<ModuleUnsandboxedPlanView>>? PlanModuleUnsandboxedGrant { get; set; }
    public Func<string, ConsentGrant, string?, CancellationToken, Task<OperationHandle<ModuleUnsandboxedOutcome>>>? GrantModuleUnsandboxed { get; set; }
    public Func<string, CancellationToken, Task<ModuleUnsandboxedPlanView>>? PlanModuleUnsandboxedRevoke { get; set; }
    public Func<string, ConsentGrant, string?, CancellationToken, Task<OperationHandle<ModuleUnsandboxedOutcome>>>? RevokeModuleUnsandboxed { get; set; }
    public Func<OverviewQuery?, CancellationToken, Task<OverviewSnapshot>>? GetOverview { get; set; }
    public Func<string, CancellationToken, Task<GameCard>>? GetGame { get; set; }
    public Func<TargetsQuery, CancellationToken, Task<Page<GameTarget>>>? QueryTargets { get; set; }
    public Func<CheckpointQuery, CancellationToken, Task<Page<GameTargetCheckpoint>>>? QueryCheckpoints { get; set; }
    public Func<ContentProfilesQuery, CancellationToken, Task<Page<ContentProfile>>>? QueryContentProfiles { get; set; }
    public Func<DeploymentQuery, CancellationToken, Task<ContentDeploymentState>>? GetDeploymentState { get; set; }
    public Func<ContentUpdatesQuery, CancellationToken, Task<Page<ContentUpdateStatus>>>? QueryContentUpdates { get; set; }
    public Func<LaunchCommand, CancellationToken, Task<LaunchPlanView>>? PreviewLaunch { get; set; }
    public Func<string, string, CancellationToken, Task<EffectPlanView>>? PlanTargetSwitch { get; set; }
    public Func<TargetSelectCommand, string?, CancellationToken, Task<OperationHandle<GameTarget>>>? SelectTarget { get; set; }
    public Func<GameTargetCreateCommand, string?, CancellationToken, Task<OperationHandle<GameTarget>>>? CreateTarget { get; set; }
    public Func<GameTargetDeleteCommand, string?, CancellationToken, Task<OperationHandle<GameTarget>>>? DeleteTarget { get; set; }
    public Func<CheckpointCreateCommand, string?, CancellationToken, Task<OperationHandle<GameTargetCheckpoint>>>? CreateCheckpoint { get; set; }
    public Func<CheckpointRestoreCommand, string?, CancellationToken, Task<OperationHandle<GameTargetCheckpointRestore>>>? RestoreCheckpoint { get; set; }
    public Func<LaunchCommand, ConsentGrant, string?, CancellationToken, Task<OperationHandle<LaunchOutcome>>>? Launch { get; set; }
    public Func<ContentPlanCommand, CancellationToken, Task<ContentPlanView>>? PlanContent { get; set; }
    public Func<ContentApplyCommand, string?, CancellationToken, Task<OperationHandle<ContentApplyOutcome>>>? ApplyContent { get; set; }
    public Func<ContentToggleCommand, CancellationToken, Task<ContentProfile>>? SetContentEnabled { get; set; }
    public Func<ContentOrderCommand, CancellationToken, Task<ContentProfile>>? ReorderContent { get; set; }
    public Func<ContentSortCommand, CancellationToken, Task<ContentProfile>>? SortContent { get; set; }
    public Func<DeploymentQuery, CancellationToken, Task<ContentDeploymentPlanView>>? PlanDeployment { get; set; }
    public Func<DeploymentApplyCommand, string?, CancellationToken, Task<OperationHandle<ContentDeploymentResult>>>? ApplyDeployment { get; set; }
    public Func<DeploymentIngestCommand, string?, CancellationToken, Task<OperationHandle<ContentDeploymentIngestResult>>>? IngestDeployment { get; set; }
    public Func<DeploymentPurgePlanQuery, CancellationToken, Task<EffectPlanView>>? PlanDeploymentPurge { get; set; }
    public Func<DeploymentPurgeCommand, string?, CancellationToken, Task<OperationHandle<ContentDeploymentResult>>>? PurgeDeployment { get; set; }
    public Func<PackApplyPlanQuery, CancellationToken, Task<EffectPlanView>>? PlanPackApply { get; set; }
    public Func<PackApplyCommand, string?, CancellationToken, Task<OperationHandle<ContentPackResult>>>? ApplyPack { get; set; }
    public Func<PackPinCommand, string?, CancellationToken, Task<OperationHandle<ContentPackResult>>>? PinPack { get; set; }
    public Func<PackRollbackPlanQuery, CancellationToken, Task<EffectPlanView>>? PlanPackRollback { get; set; }
    public Func<PackRollbackCommand, string?, CancellationToken, Task<OperationHandle<ContentPackResult>>>? RollbackPack { get; set; }
    public Func<ContentUpdateCheckQuery, CancellationToken, Task<EffectPlanView>>? PlanContentUpdateCheck { get; set; }
    public Func<ContentUpdateCheckCommand, string?, CancellationToken, Task<OperationHandle<ContentUpdateCheckOutcome>>>? CheckContentUpdate { get; set; }
    public Func<ContentUpdatePolicyCommand, CancellationToken, Task<ContentUpdatePolicy>>? SetContentUpdatePolicy { get; set; }
    public Func<ContentUpdatePlanQuery, CancellationToken, Task<EffectPlanView>>? PlanContentUpdate { get; set; }
    public Func<ContentUpdateApplyCommand, string?, CancellationToken, Task<OperationHandle<ContentUpdateResult>>>? ApplyContentUpdate { get; set; }
    public Func<string, string, ConsentGrant, CancellationToken, Task<AccountBinding>>? SetAccountBinding { get; set; }
    public Func<AccountLoginCommand, ConsentGrant, string?, CancellationToken, Task<OperationHandle<AccountLoginOutcome>>>? StartLogin { get; set; }
    public Func<string, ConsentGrant, string?, CancellationToken, Task<OperationHandle<AccountRefreshOutcome>>>? RefreshAccount { get; set; }
    public Func<string, ConsentGrant, string?, CancellationToken, Task<OperationHandle<AccountRemoveOutcome>>>? RemoveAccount { get; set; }
    public Func<CancellationToken, Task<SettingsSnapshot>>? GetSettings { get; set; }
    public Func<string, CancellationToken, Task<SettingView>>? GetSetting { get; set; }
    public Func<string, string, ConsentGrant, CancellationToken, Task<SettingView>>? SetSetting { get; set; }
    public Func<CancellationToken, Task<LocalIdentity?>>? GetLocalIdentity { get; set; }
    public Func<string, ConsentGrant, CancellationToken, Task<LocalIdentity>>? RenameLocalIdentity { get; set; }
    public Func<CancellationToken, Task<DoctorReport>>? GetDoctorReport { get; set; }
    public Func<InstanceDiagnosticsQuery, CancellationToken, Task<InstanceDiagnosticsReport>>? QueryInstanceDiagnostics { get; set; }
    public Func<string, string, CancellationToken, Task<InstanceDiagnosticsReport?>>? GetLastInstanceDiagnostics { get; set; }
    public Func<InstanceLogQuery, CancellationToken, Task<InstanceLogTail>>? ReadInstanceLog { get; set; }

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
        GetDoctorReport?.Invoke(ct)
        ?? throw new NotSupportedException("GetDoctorReportAsync is not configured.");

    public Task<InstanceDiagnosticsReport> QueryInstanceDiagnosticsAsync(
        InstanceDiagnosticsQuery query, CancellationToken ct = default) =>
        QueryInstanceDiagnostics?.Invoke(query, ct)
        ?? throw new NotSupportedException("QueryInstanceDiagnosticsAsync is not configured.");

    public Task<InstanceDiagnosticsReport?> GetLastInstanceDiagnosticsAsync(
        string gameId, string instanceId, CancellationToken ct = default) =>
        GetLastInstanceDiagnostics?.Invoke(gameId, instanceId, ct)
        ?? throw new NotSupportedException("GetLastInstanceDiagnosticsAsync is not configured.");

    public Task<InstanceLogTail> ReadInstanceLogAsync(
        InstanceLogQuery query, CancellationToken ct = default) =>
        ReadInstanceLog?.Invoke(query, ct)
        ?? throw new NotSupportedException("ReadInstanceLogAsync is not configured.");

    public Task<Page<GameTarget>> QueryTargetsAsync(TargetsQuery query, CancellationToken ct = default) =>
        QueryTargets?.Invoke(query, ct)
        ?? throw new NotSupportedException("QueryTargetsAsync is not configured.");

    public Task<GameTarget> GetTargetAsync(string gameId, string targetId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanTargetSwitchAsync(string gameId, string targetId, CancellationToken ct = default) =>
        PlanTargetSwitch?.Invoke(gameId, targetId, ct)
        ?? throw new NotSupportedException("PlanTargetSwitchAsync is not configured.");

    public Task<OperationHandle<GameTarget>> SelectTargetAsync(
        TargetSelectCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        SelectTarget?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("SelectTargetAsync is not configured.");

    public Task<OperationHandle<GameTarget>> CreateTargetAsync(
        GameTargetCreateCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        CreateTarget?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("CreateTargetAsync is not configured.");

    public Task<OperationHandle<GameTarget>> DeleteTargetAsync(
        GameTargetDeleteCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        DeleteTarget?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("DeleteTargetAsync is not configured.");

    public Task<Page<GameTargetCheckpoint>> QueryCheckpointsAsync(
        CheckpointQuery query, CancellationToken ct = default) =>
        QueryCheckpoints?.Invoke(query, ct)
        ?? throw new NotSupportedException("QueryCheckpointsAsync is not configured.");

    public Task<OperationHandle<GameTargetCheckpoint>> CreateCheckpointAsync(
        CheckpointCreateCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        CreateCheckpoint?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("CreateCheckpointAsync is not configured.");

    public Task<OperationHandle<GameTargetCheckpointRestore>> RestoreCheckpointAsync(
        CheckpointRestoreCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        RestoreCheckpoint?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("RestoreCheckpointAsync is not configured.");

    public Task<LaunchPlanView> PreviewLaunchAsync(LaunchCommand command, CancellationToken ct = default) =>
        PreviewLaunch?.Invoke(command, ct)
        ?? throw new NotSupportedException("PreviewLaunchAsync is not configured.");

    public Task<OperationHandle<LaunchOutcome>> LaunchAsync(
        LaunchCommand command, ConsentGrant consent, string? idempotencyKey = null, CancellationToken ct = default) =>
        Launch?.Invoke(command, consent, idempotencyKey, ct)
        ?? throw new NotSupportedException("LaunchAsync is not configured.");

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
        PlanContent?.Invoke(command, ct)
        ?? throw new NotSupportedException("PlanContentAsync is not configured.");

    public Task<OperationHandle<ContentApplyOutcome>> ApplyContentAsync(
        ContentApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        ApplyContent?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("ApplyContentAsync is not configured.");

    public Task<ContentProfile> SetContentEnabledAsync(ContentToggleCommand command, CancellationToken ct = default) =>
        SetContentEnabled?.Invoke(command, ct)
        ?? throw new NotSupportedException("SetContentEnabledAsync is not configured.");

    public Task<ContentProfile> ReorderContentAsync(ContentOrderCommand command, CancellationToken ct = default) =>
        ReorderContent?.Invoke(command, ct)
        ?? throw new NotSupportedException("ReorderContentAsync is not configured.");

    public Task<ContentProfile> SortContentAsync(ContentSortCommand command, CancellationToken ct = default) =>
        SortContent?.Invoke(command, ct)
        ?? throw new NotSupportedException("SortContentAsync is not configured.");

    public Task<ContentDeploymentState> GetDeploymentStateAsync(
        DeploymentQuery query, CancellationToken ct = default) =>
        GetDeploymentState?.Invoke(query, ct)
        ?? throw new NotSupportedException("GetDeploymentStateAsync is not configured.");

    public Task<ContentDeploymentPlanView> PlanDeploymentAsync(
        DeploymentQuery query, CancellationToken ct = default) =>
        PlanDeployment?.Invoke(query, ct)
        ?? throw new NotSupportedException("PlanDeploymentAsync is not configured.");

    public Task<OperationHandle<ContentDeploymentResult>> ApplyDeploymentAsync(
        DeploymentApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        ApplyDeployment?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("ApplyDeploymentAsync is not configured.");

    public Task<LauncherContentDeploymentVerification> VerifyDeploymentAsync(
        DeploymentQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentDeploymentIngestResult>> IngestDeploymentAsync(
        DeploymentIngestCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        IngestDeployment?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("IngestDeploymentAsync is not configured.");

    public Task<EffectPlanView> PlanDeploymentPurgeAsync(
        DeploymentPurgePlanQuery query, CancellationToken ct = default) =>
        PlanDeploymentPurge?.Invoke(query, ct)
        ?? throw new NotSupportedException("PlanDeploymentPurgeAsync is not configured.");

    public Task<OperationHandle<ContentDeploymentResult>> PurgeDeploymentAsync(
        DeploymentPurgeCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        PurgeDeployment?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("PurgeDeploymentAsync is not configured.");

    public Task<Page<ContentPackGeneration>> QueryPackGenerationsAsync(
        PackQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentPackCheck> CheckPackAsync(PackCheckQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanPackApplyAsync(PackApplyPlanQuery query, CancellationToken ct = default) =>
        PlanPackApply?.Invoke(query, ct)
        ?? throw new NotSupportedException("PlanPackApplyAsync is not configured.");

    public Task<OperationHandle<ContentPackResult>> ApplyPackAsync(
        PackApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        ApplyPack?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("ApplyPackAsync is not configured.");

    public Task<OperationHandle<ContentPackResult>> PinPackAsync(
        PackPinCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        PinPack?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("PinPackAsync is not configured.");

    public Task<EffectPlanView> PlanPackRollbackAsync(PackRollbackPlanQuery query, CancellationToken ct = default) =>
        PlanPackRollback?.Invoke(query, ct)
        ?? throw new NotSupportedException("PlanPackRollbackAsync is not configured.");

    public Task<OperationHandle<ContentPackResult>> RollbackPackAsync(
        PackRollbackCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        RollbackPack?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("RollbackPackAsync is not configured.");

    public Task<Page<ContentUpdateStatus>> QueryContentUpdatesAsync(
        ContentUpdatesQuery query, CancellationToken ct = default) =>
        QueryContentUpdates?.Invoke(query, ct)
        ?? throw new NotSupportedException("QueryContentUpdatesAsync is not configured.");

    public Task<EffectPlanView> PlanContentUpdateCheckAsync(
        ContentUpdateCheckQuery query, CancellationToken ct = default) =>
        PlanContentUpdateCheck?.Invoke(query, ct)
        ?? throw new NotSupportedException("PlanContentUpdateCheckAsync is not configured.");

    public Task<OperationHandle<ContentUpdateCheckOutcome>> CheckContentUpdateAsync(
        ContentUpdateCheckCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        CheckContentUpdate?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("CheckContentUpdateAsync is not configured.");

    public Task<ContentUpdatePolicy> SetContentUpdatePolicyAsync(
        ContentUpdatePolicyCommand command, CancellationToken ct = default) =>
        SetContentUpdatePolicy?.Invoke(command, ct)
        ?? throw new NotSupportedException("SetContentUpdatePolicyAsync is not configured.");

    public Task<EffectPlanView> PlanContentUpdateAsync(ContentUpdatePlanQuery query, CancellationToken ct = default) =>
        PlanContentUpdate?.Invoke(query, ct)
        ?? throw new NotSupportedException("PlanContentUpdateAsync is not configured.");

    public Task<OperationHandle<ContentUpdateResult>> ApplyContentUpdateAsync(
        ContentUpdateApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        ApplyContentUpdate?.Invoke(command, idempotencyKey, ct)
        ?? throw new NotSupportedException("ApplyContentUpdateAsync is not configured.");

    public Task<AccountsState> QueryAccountsAsync(AccountsQuery? query = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<AccountBinding>> QueryAccountBindingsAsync(
        string? consumerId = null, PageRequest? page = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<AccountBinding> SetAccountBindingAsync(
        string consumerId, string accountId, ConsentGrant consent, CancellationToken ct = default) =>
        SetAccountBinding?.Invoke(consumerId, accountId, consent, ct)
        ?? throw new NotSupportedException("SetAccountBindingAsync is not configured.");

    public Task<OperationHandle<AccountLoginOutcome>> StartLoginAsync(
        AccountLoginCommand command, ConsentGrant consent, string? idempotencyKey = null, CancellationToken ct = default) =>
        StartLogin?.Invoke(command, consent, idempotencyKey, ct)
        ?? throw new NotSupportedException("StartLoginAsync is not configured.");

    public Task<OperationHandle<AccountRefreshOutcome>> RefreshAccountAsync(
        string accountId, ConsentGrant consent, string? idempotencyKey = null, CancellationToken ct = default) =>
        RefreshAccount?.Invoke(accountId, consent, idempotencyKey, ct)
        ?? throw new NotSupportedException("RefreshAccountAsync is not configured.");

    public Task<OperationHandle<AccountRemoveOutcome>> RemoveAccountAsync(
        string accountId, ConsentGrant consent, string? idempotencyKey = null, CancellationToken ct = default) =>
        RemoveAccount?.Invoke(accountId, consent, idempotencyKey, ct)
        ?? throw new NotSupportedException("RemoveAccountAsync is not configured.");

    public Task<SettingsSnapshot> GetSettingsAsync(CancellationToken ct = default) =>
        GetSettings?.Invoke(ct)
        ?? throw new NotSupportedException("GetSettingsAsync is not configured.");

    public Task<SettingView> GetSettingAsync(string key, CancellationToken ct = default) =>
        GetSetting?.Invoke(key, ct)
        ?? throw new NotSupportedException("GetSettingAsync is not configured.");

    public Task<SettingView> SetSettingAsync(
        string key, string value, ConsentGrant consent, CancellationToken ct = default) =>
        SetSetting?.Invoke(key, value, consent, ct)
        ?? throw new NotSupportedException("SetSettingAsync is not configured.");

    public Task<LocalIdentity?> GetLocalIdentityAsync(CancellationToken ct = default) =>
        GetLocalIdentity?.Invoke(ct)
        ?? throw new NotSupportedException("GetLocalIdentityAsync is not configured.");

    public Task<LocalIdentity> RenameLocalIdentityAsync(
        string displayName, ConsentGrant consent, CancellationToken ct = default) =>
        RenameLocalIdentity?.Invoke(displayName, consent, ct)
        ?? throw new NotSupportedException("RenameLocalIdentityAsync is not configured.");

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

    public Task<ApplicationInstallTriggerSnapshot> QueryApplicationInstallTriggersAsync(
        bool refresh = false, CancellationToken ct = default) =>
        QueryApplicationInstallTriggers?.Invoke(refresh, ct)
        ?? throw ApplicationTriggersUnavailable();

    public Task<ModuleInstallPlanView> PlanModuleInstallAsync(
        ModuleInstallRequest request, CancellationToken ct = default) =>
        PlanModuleInstall?.Invoke(request, ct)
        ?? throw ModuleInstallUnavailable();

    public Task<OperationHandle<ModuleInstallOutcome>> InstallModuleAsync(
        ModuleInstallRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        InstallModule?.Invoke(request, consent, idempotencyKey, ct)
        ?? throw ModuleInstallUnavailable();

    public Task<ModuleUnsandboxedPlanView> PlanModuleUnsandboxedGrantAsync(
        string moduleId, CancellationToken ct = default) =>
        PlanModuleUnsandboxedGrant?.Invoke(moduleId, ct)
        ?? throw UnsandboxedUnavailable();

    public Task<OperationHandle<ModuleUnsandboxedOutcome>> GrantModuleUnsandboxedAsync(
        string moduleId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        GrantModuleUnsandboxed?.Invoke(moduleId, consent, idempotencyKey, ct)
        ?? throw UnsandboxedUnavailable();

    public Task<ModuleUnsandboxedPlanView> PlanModuleUnsandboxedRevokeAsync(
        string moduleId, CancellationToken ct = default) =>
        PlanModuleUnsandboxedRevoke?.Invoke(moduleId, ct)
        ?? throw UnsandboxedUnavailable();

    public Task<OperationHandle<ModuleUnsandboxedOutcome>> RevokeModuleUnsandboxedAsync(
        string moduleId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        RevokeModuleUnsandboxed?.Invoke(moduleId, consent, idempotencyKey, ct)
        ?? throw UnsandboxedUnavailable();

    public Task<EffectPlanView> PlanSurfaceInstallAsync(
        SurfaceInstallRequest request, CancellationToken ct = default) =>
        PlanSurfaceInstall?.Invoke(request, ct)
        ?? throw SurfaceInstallUnavailable();

    public Task<OperationHandle<bool>> InstallSurfacePackageAsync(
        SurfaceInstallRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        InstallSurfacePackage?.Invoke(request, consent, idempotencyKey, ct)
        ?? throw SurfaceInstallUnavailable();

    public Task<EffectPlanView> PlanSurfaceFormAsync(
        SurfaceFormRequest request, CancellationToken ct = default) =>
        PlanSurfaceForm?.Invoke(request, ct)
        ?? throw SurfaceFormUnavailable();

    public Task<OperationHandle<bool>> SubmitSurfaceFormAsync(
        SurfaceFormRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        SubmitSurfaceForm?.Invoke(request, consent, idempotencyKey, ct)
        ?? throw SurfaceFormUnavailable();

    public Task<SurfaceExchangeResult> ExchangeSurfaceAsync(
        SurfaceExchangeRequest request, CancellationToken ct = default) =>
        ExchangeSurface?.Invoke(request, ct)
        ?? throw SurfaceExchangeUnavailable();

    public Task<EffectPlanView> PlanSurfaceExchangeAsync(
        SurfaceExchangeRequest request, CancellationToken ct = default) =>
        PlanSurfaceExchange?.Invoke(request, ct)
        ?? throw SurfaceExchangeUnavailable();

    public Task<SurfaceExchangeResult> SubmitSurfaceExchangeAsync(
        SurfaceExchangeRequest request,
        ConsentGrant consent,
        CancellationToken ct = default) =>
        SubmitSurfaceExchange?.Invoke(request, consent, ct)
        ?? throw SurfaceExchangeUnavailable();

    private static ApiException SurfaceExchangeUnavailable() =>
        new(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            "Surface exchange is not provided by this scripted application API.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["capability"] = "surface.exchange",
                ["missingApi"] = nameof(ISurfaceExchangeApi),
            }));

    private static ApiException SurfaceFormUnavailable() =>
        new(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            "Surface form submission is not provided by this scripted application API.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operation"] = "surface.form",
                ["missingApi"] = nameof(ISurfaceFormApi),
            }));

    private static ApiException SurfaceInstallUnavailable() =>
        new(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            "Surface package installation is not provided by this scripted application API.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operation"] = "surface.install",
                ["missingApi"] = nameof(ISurfaceInstallApi),
            }));

    private static ApiException ModuleInstallUnavailable() =>
        new(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            "Typed module installation is not provided by this scripted application API.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["capability"] = "modules",
            }));

    private static ApiException UnsandboxedUnavailable() =>
        new(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            "Per-module unsandboxed grants are not provided by this scripted application API.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["capability"] = "modules",
            }));

    private static ApiException ApplicationTriggersUnavailable() =>
        new(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            "Application-install trigger snapshots are not provided by this scripted application API.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["capability"] = "application-triggers",
            }));
}
