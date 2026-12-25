using System.Text.Json.Serialization;
using Re.Product.Api;

namespace Re.Daemon.Protocol;

/// <summary>Closed client-to-server call union. Every <see cref="IApplicationApi"/>,
/// <see cref="ISurfaceApi"/>, <see cref="ISurfaceInstallApi"/>,
/// <see cref="ISurfaceFormApi"/> and <see cref="ISurfaceExchangeApi"/> method plus each daemon
/// control call maps to exactly one derived record; the JSON discriminator is <c>type</c>.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
// Queries, plans and single-step calls.
[JsonDerivedType(typeof(GetOverviewCall), "get-overview")]
[JsonDerivedType(typeof(GetGameCall), "get-game")]
[JsonDerivedType(typeof(GetDoctorReportCall), "get-doctor-report")]
[JsonDerivedType(typeof(QueryInstanceDiagnosticsCall), "query-instance-diagnostics")]
[JsonDerivedType(typeof(GetLastInstanceDiagnosticsCall), "get-last-instance-diagnostics")]
[JsonDerivedType(typeof(ReadInstanceLogCall), "read-instance-log")]
[JsonDerivedType(typeof(QueryTargetsCall), "query-targets")]
[JsonDerivedType(typeof(GetTargetCall), "get-target")]
[JsonDerivedType(typeof(PlanTargetSwitchCall), "plan-target-switch")]
[JsonDerivedType(typeof(QueryCheckpointsCall), "query-checkpoints")]
[JsonDerivedType(typeof(PreviewLaunchCall), "preview-launch")]
[JsonDerivedType(typeof(QueryContentProfilesCall), "query-content-profiles")]
[JsonDerivedType(typeof(GetContentProfileCall), "get-content-profile")]
[JsonDerivedType(typeof(SearchContentCall), "search-content")]
[JsonDerivedType(typeof(PlanContentCall), "plan-content")]
[JsonDerivedType(typeof(SetContentEnabledCall), "set-content-enabled")]
[JsonDerivedType(typeof(ReorderContentCall), "reorder-content")]
[JsonDerivedType(typeof(SortContentCall), "sort-content")]
[JsonDerivedType(typeof(GetDeploymentStateCall), "get-deployment-state")]
[JsonDerivedType(typeof(PlanDeploymentCall), "plan-deployment")]
[JsonDerivedType(typeof(VerifyDeploymentCall), "verify-deployment")]
[JsonDerivedType(typeof(PlanDeploymentPurgeCall), "plan-deployment-purge")]
[JsonDerivedType(typeof(QueryPackGenerationsCall), "query-pack-generations")]
[JsonDerivedType(typeof(CheckPackCall), "check-pack")]
[JsonDerivedType(typeof(PlanPackApplyCall), "plan-pack-apply")]
[JsonDerivedType(typeof(PlanPackRollbackCall), "plan-pack-rollback")]
[JsonDerivedType(typeof(QueryContentUpdatesCall), "query-content-updates")]
[JsonDerivedType(typeof(PlanContentUpdateCheckCall), "plan-content-update-check")]
[JsonDerivedType(typeof(SetContentUpdatePolicyCall), "set-content-update-policy")]
[JsonDerivedType(typeof(PlanContentUpdateCall), "plan-content-update")]
[JsonDerivedType(typeof(QueryAccountsCall), "query-accounts")]
[JsonDerivedType(typeof(QueryAccountBindingsCall), "query-account-bindings")]
[JsonDerivedType(typeof(SetAccountBindingCall), "set-account-binding")]
[JsonDerivedType(typeof(EditSurfaceCall), "edit-surface")]
[JsonDerivedType(typeof(PlanSurfaceInstallCall), "plan-surface-install")]
[JsonDerivedType(typeof(PlanSurfaceFormCall), "plan-surface-form")]
[JsonDerivedType(typeof(PlanSurfaceExchangeCall), "plan-surface-exchange")]
[JsonDerivedType(typeof(ExchangeSurfaceCall), "exchange-surface")]
[JsonDerivedType(typeof(QueryOperationsCall), "query-operations")]
[JsonDerivedType(typeof(GetOperationCall), "get-operation")]
[JsonDerivedType(typeof(CancelOperationCall), "cancel-operation")]
[JsonDerivedType(typeof(AnswerPromptCall), "answer-prompt")]
[JsonDerivedType(typeof(GetSettingsCall), "get-settings")]
[JsonDerivedType(typeof(GetSettingCall), "get-setting")]
[JsonDerivedType(typeof(SetSettingCall), "set-setting")]
[JsonDerivedType(typeof(GetLocalIdentityCall), "get-local-identity")]
[JsonDerivedType(typeof(RenameLocalIdentityCall), "rename-local-identity")]
[JsonDerivedType(typeof(QueryModulesCall), "query-modules")]
[JsonDerivedType(typeof(GetModuleCall), "get-module")]
[JsonDerivedType(typeof(QueryModuleRegistryCall), "query-module-registry")]
[JsonDerivedType(typeof(QueryApplicationInstallTriggersCall), "query-application-install-triggers")]
[JsonDerivedType(typeof(PlanModuleInstallCall), "plan-module-install")]
[JsonDerivedType(typeof(PlanModuleUnsandboxedGrantCall), "plan-module-unsandboxed-grant")]
[JsonDerivedType(typeof(PlanModuleUnsandboxedRevokeCall), "plan-module-unsandboxed-revoke")]
// Operation starts, each carrying a client-supplied idempotency key.
[JsonDerivedType(typeof(SelectTargetCall), "select-target")]
[JsonDerivedType(typeof(CreateTargetCall), "create-target")]
[JsonDerivedType(typeof(DeleteTargetCall), "delete-target")]
[JsonDerivedType(typeof(CreateCheckpointCall), "create-checkpoint")]
[JsonDerivedType(typeof(RestoreCheckpointCall), "restore-checkpoint")]
[JsonDerivedType(typeof(LaunchCall), "launch")]
[JsonDerivedType(typeof(ApplyContentCall), "apply-content")]
[JsonDerivedType(typeof(ApplyDeploymentCall), "apply-deployment")]
[JsonDerivedType(typeof(IngestDeploymentCall), "ingest-deployment")]
[JsonDerivedType(typeof(PurgeDeploymentCall), "purge-deployment")]
[JsonDerivedType(typeof(ApplyPackCall), "apply-pack")]
[JsonDerivedType(typeof(PinPackCall), "pin-pack")]
[JsonDerivedType(typeof(RollbackPackCall), "rollback-pack")]
[JsonDerivedType(typeof(CheckContentUpdateCall), "check-content-update")]
[JsonDerivedType(typeof(ApplyContentUpdateCall), "apply-content-update")]
[JsonDerivedType(typeof(StartLoginCall), "start-login")]
[JsonDerivedType(typeof(RefreshAccountCall), "refresh-account")]
[JsonDerivedType(typeof(RemoveAccountCall), "remove-account")]
[JsonDerivedType(typeof(InstallModuleCall), "install-module")]
[JsonDerivedType(typeof(InstallSurfacePackageCall), "install-surface-package")]
[JsonDerivedType(typeof(SubmitSurfaceFormCall), "submit-surface-form")]
[JsonDerivedType(typeof(SubmitSurfaceExchangeCall), "submit-surface-exchange")]
[JsonDerivedType(typeof(GrantModuleUnsandboxedCall), "grant-module-unsandboxed")]
[JsonDerivedType(typeof(RevokeModuleUnsandboxedCall), "revoke-module-unsandboxed")]
// Outcome read and stream opens.
[JsonDerivedType(typeof(GetOperationOutcomeCall), "get-operation-outcome")]
[JsonDerivedType(typeof(WatchOperationCall), "watch-operation")]
[JsonDerivedType(typeof(WatchStateCall), "watch-state")]
// Daemon control calls (see DaemonControl.cs).
[JsonDerivedType(typeof(AcknowledgeResyncCall), "acknowledge-resync")]
[JsonDerivedType(typeof(StatusCall), "status")]
[JsonDerivedType(typeof(StopCall), "stop")]
[JsonDerivedType(typeof(DrainCall), "drain")]
[JsonDerivedType(typeof(CancelDrainCall), "cancel-drain")]
[JsonDerivedType(typeof(ReloadCall), "reload")]
public abstract record DaemonCall;

/// <summary>Reads the home overview snapshot.</summary>
public sealed record GetOverviewCall(OverviewQuery? Query) : DaemonCall;

/// <summary>Reads one installed game card.</summary>
public sealed record GetGameCall([property: JsonRequired] string GameId) : DaemonCall;

/// <summary>Runs the product health inspection.</summary>
public sealed record GetDoctorReportCall() : DaemonCall;

/// <summary>Runs one bounded on-demand instance diagnostic read.</summary>
public sealed record QueryInstanceDiagnosticsCall(
    [property: JsonRequired] InstanceDiagnosticsQuery Query) : DaemonCall;

/// <summary>Reads the persisted last-session diagnostic snapshot for one instance.</summary>
public sealed record GetLastInstanceDiagnosticsCall(
    [property: JsonRequired] string GameId,
    [property: JsonRequired] string InstanceId) : DaemonCall;

/// <summary>Reads one bounded redacted tail of a declared instance log source.</summary>
public sealed record ReadInstanceLogCall(
    [property: JsonRequired] InstanceLogQuery Query) : DaemonCall;

/// <summary>Lists canonical game targets with bounded paging.</summary>
public sealed record QueryTargetsCall([property: JsonRequired] TargetsQuery Query) : DaemonCall;

/// <summary>Reads one target.</summary>
public sealed record GetTargetCall(
    [property: JsonRequired] string GameId,
    [property: JsonRequired] string TargetId) : DaemonCall;

/// <summary>Plans one target switch.</summary>
public sealed record PlanTargetSwitchCall(
    [property: JsonRequired] string GameId,
    [property: JsonRequired] string TargetId) : DaemonCall;

/// <summary>Lists local target checkpoints.</summary>
public sealed record QueryCheckpointsCall([property: JsonRequired] CheckpointQuery Query) : DaemonCall;

/// <summary>Previews one launch without starting a process.</summary>
public sealed record PreviewLaunchCall([property: JsonRequired] LaunchCommand Command) : DaemonCall;

/// <summary>Lists installed content profiles.</summary>
public sealed record QueryContentProfilesCall(
    [property: JsonRequired] ContentProfilesQuery Query) : DaemonCall;

/// <summary>Reads one content profile.</summary>
public sealed record GetContentProfileCall(
    [property: JsonRequired] string GameId,
    [property: JsonRequired] string InstanceId) : DaemonCall;

/// <summary>Searches one game's content catalog.</summary>
public sealed record SearchContentCall([property: JsonRequired] ContentSearchQuery Query) : DaemonCall;

/// <summary>Plans desired content.</summary>
public sealed record PlanContentCall([property: JsonRequired] ContentPlanCommand Command) : DaemonCall;

/// <summary>Toggles content entries with a single-step grant.</summary>
public sealed record SetContentEnabledCall([property: JsonRequired] ContentToggleCommand Command) : DaemonCall;

/// <summary>Reorders content entries with a single-step grant.</summary>
public sealed record ReorderContentCall([property: JsonRequired] ContentOrderCommand Command) : DaemonCall;

/// <summary>Sorts content through the game contribution.</summary>
public sealed record SortContentCall([property: JsonRequired] ContentSortCommand Command) : DaemonCall;

/// <summary>Reads one deployment state.</summary>
public sealed record GetDeploymentStateCall([property: JsonRequired] DeploymentQuery Query) : DaemonCall;

/// <summary>Plans one deployment.</summary>
public sealed record PlanDeploymentCall([property: JsonRequired] DeploymentQuery Query) : DaemonCall;

/// <summary>Deep-verifies one deployment.</summary>
public sealed record VerifyDeploymentCall([property: JsonRequired] DeploymentQuery Query) : DaemonCall;

/// <summary>Plans one deployment purge.</summary>
public sealed record PlanDeploymentPurgeCall(
    [property: JsonRequired] DeploymentPurgePlanQuery Query) : DaemonCall;

/// <summary>Lists content pack generations.</summary>
public sealed record QueryPackGenerationsCall([property: JsonRequired] PackQuery Query) : DaemonCall;

/// <summary>Checks whether one pack may move to another generation.</summary>
public sealed record CheckPackCall([property: JsonRequired] PackCheckQuery Query) : DaemonCall;

/// <summary>Plans a pack apply.</summary>
public sealed record PlanPackApplyCall([property: JsonRequired] PackApplyPlanQuery Query) : DaemonCall;

/// <summary>Plans a pack rollback.</summary>
public sealed record PlanPackRollbackCall([property: JsonRequired] PackRollbackPlanQuery Query) : DaemonCall;

/// <summary>Lists managed content update status.</summary>
public sealed record QueryContentUpdatesCall([property: JsonRequired] ContentUpdatesQuery Query) : DaemonCall;

/// <summary>Plans an explicit provider update check.</summary>
public sealed record PlanContentUpdateCheckCall(
    [property: JsonRequired] ContentUpdateCheckQuery Query) : DaemonCall;

/// <summary>Sets one game's durable content update policy.</summary>
public sealed record SetContentUpdatePolicyCall(
    [property: JsonRequired] ContentUpdatePolicyCommand Command) : DaemonCall;

/// <summary>Plans one managed content update.</summary>
public sealed record PlanContentUpdateCall([property: JsonRequired] ContentUpdatePlanQuery Query) : DaemonCall;

/// <summary>Applies one typed surface edit through the owning provider.</summary>
public sealed record EditSurfaceCall(
    [property: JsonRequired] SurfaceEdit Edit) : DaemonCall;

/// <summary>Plans one reviewed package install from a surface offer.</summary>
public sealed record PlanSurfaceInstallCall(
    [property: JsonRequired] SurfaceInstallRequest Request) : DaemonCall;

/// <summary>Plans one reviewed provider-owned surface form submission.</summary>
public sealed record PlanSurfaceFormCall(
    [property: JsonRequired] SurfaceFormRequest Request) : DaemonCall;

/// <summary>Plans one declared private surface exchange.</summary>
public sealed record PlanSurfaceExchangeCall(
    [property: JsonRequired] SurfaceExchangeRequest Request) : DaemonCall;

/// <summary>Runs one declared read-only private surface exchange and returns its direct result.</summary>
public sealed record ExchangeSurfaceCall(
    [property: JsonRequired] SurfaceExchangeRequest Request) : DaemonCall;

/// <summary>Reads non-secret accounts and providers.</summary>
public sealed record QueryAccountsCall(AccountsQuery? Query) : DaemonCall;

/// <summary>Lists consumer account bindings.</summary>
public sealed record QueryAccountBindingsCall(string? ConsumerId, PageRequest? Page) : DaemonCall;

/// <summary>Selects an account for one consumer after explicit consent.</summary>
public sealed record SetAccountBindingCall(
    [property: JsonRequired] string ConsumerId,
    [property: JsonRequired] string AccountId,
    [property: JsonRequired] ConsentGrant Consent) : DaemonCall;

/// <summary>Lists hosted operations.</summary>
public sealed record QueryOperationsCall([property: JsonRequired] OperationsQuery Query) : DaemonCall;

/// <summary>Reads one operation summary, or null when unknown.</summary>
public sealed record GetOperationCall([property: JsonRequired] string OperationId) : DaemonCall;

/// <summary>Requests cooperative operation cancellation.</summary>
public sealed record CancelOperationCall([property: JsonRequired] string OperationId) : DaemonCall;

/// <summary>Answers one pending operation prompt.</summary>
public sealed record AnswerPromptCall(
    [property: JsonRequired] string OperationId,
    [property: JsonRequired] PromptAnswer Answer) : DaemonCall;

/// <summary>Reads every product setting.</summary>
public sealed record GetSettingsCall() : DaemonCall;

/// <summary>Reads one product setting.</summary>
public sealed record GetSettingCall([property: JsonRequired] string Key) : DaemonCall;

/// <summary>Stores one validated product setting after explicit consent.</summary>
public sealed record SetSettingCall(
    [property: JsonRequired] string Key,
    [property: JsonRequired] string Value,
    [property: JsonRequired] ConsentGrant Consent) : DaemonCall;

/// <summary>Reads the local identity, or null before first use.</summary>
public sealed record GetLocalIdentityCall() : DaemonCall;

/// <summary>Renames the local identity after explicit consent.</summary>
public sealed record RenameLocalIdentityCall(
    [property: JsonRequired] string DisplayName,
    [property: JsonRequired] ConsentGrant Consent) : DaemonCall;

/// <summary>Starts a target switch operation.</summary>
public sealed record SelectTargetCall(
    [property: JsonRequired] TargetSelectCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a target creation operation.</summary>
public sealed record CreateTargetCall(
    [property: JsonRequired] GameTargetCreateCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a target deletion operation.</summary>
public sealed record DeleteTargetCall(
    [property: JsonRequired] GameTargetDeleteCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a checkpoint capture operation.</summary>
public sealed record CreateCheckpointCall(
    [property: JsonRequired] CheckpointCreateCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a checkpoint restore operation.</summary>
public sealed record RestoreCheckpointCall(
    [property: JsonRequired] CheckpointRestoreCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a launch operation after explicit consent.</summary>
public sealed record LaunchCall(
    [property: JsonRequired] LaunchCommand Command,
    [property: JsonRequired] ConsentGrant Consent,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a content apply operation.</summary>
public sealed record ApplyContentCall(
    [property: JsonRequired] ContentApplyCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a deployment apply operation.</summary>
public sealed record ApplyDeploymentCall(
    [property: JsonRequired] DeploymentApplyCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a deployment ingest operation.</summary>
public sealed record IngestDeploymentCall(
    [property: JsonRequired] DeploymentIngestCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a deployment purge operation.</summary>
public sealed record PurgeDeploymentCall(
    [property: JsonRequired] DeploymentPurgeCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a pack apply operation.</summary>
public sealed record ApplyPackCall(
    [property: JsonRequired] PackApplyCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a pack pin operation.</summary>
public sealed record PinPackCall(
    [property: JsonRequired] PackPinCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a pack rollback operation.</summary>
public sealed record RollbackPackCall(
    [property: JsonRequired] PackRollbackCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts an explicit content update check operation.</summary>
public sealed record CheckContentUpdateCall(
    [property: JsonRequired] ContentUpdateCheckCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts a content update apply operation.</summary>
public sealed record ApplyContentUpdateCall(
    [property: JsonRequired] ContentUpdateApplyCommand Command,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts an account sign-in operation after explicit consent.</summary>
public sealed record StartLoginCall(
    [property: JsonRequired] AccountLoginCommand Command,
    [property: JsonRequired] ConsentGrant Consent,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts an account refresh operation after explicit consent.</summary>
public sealed record RefreshAccountCall(
    [property: JsonRequired] string AccountId,
    [property: JsonRequired] ConsentGrant Consent,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts an account removal operation after explicit consent.</summary>
public sealed record RemoveAccountCall(
    [property: JsonRequired] string AccountId,
    [property: JsonRequired] ConsentGrant Consent,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Reads one typed operation outcome without a generic client-side type parameter.</summary>
public sealed record GetOperationOutcomeCall(
    [property: JsonRequired] string OperationId,
    [property: JsonRequired] OperationResultContract ExpectedContract) : DaemonCall;

/// <summary>Opens a replay-then-tail operation event stream.</summary>
public sealed record WatchOperationCall(
    [property: JsonRequired] string OperationId,
    [property: JsonRequired] long AfterSequence) : DaemonCall;

/// <summary>Opens a state event stream after a cursor and optional filter.</summary>
public sealed record WatchStateCall(
    [property: JsonRequired] StateCursor Cursor,
    StateQuery? Filter) : DaemonCall;

/// <summary>Reads the installed module inventory and trust/health observation.</summary>
public sealed record QueryModulesCall(ModulesQuery? Query) : DaemonCall;

/// <summary>Reads one installed module's detail by id.</summary>
public sealed record GetModuleCall([property: JsonRequired] string ModuleId) : DaemonCall;

/// <summary>Reads and verifies signed module registry offers without installing.</summary>
public sealed record QueryModuleRegistryCall(ModuleRegistryQuery? Query) : DaemonCall;

/// <summary>Reads the host's bounded application-install trigger snapshot.</summary>
public sealed record QueryApplicationInstallTriggersCall(
    [property: JsonRequired] bool Refresh) : DaemonCall;

/// <summary>Plans one typed module install without committing package state.</summary>
public sealed record PlanModuleInstallCall(
    [property: JsonRequired] ModuleInstallRequest Request) : DaemonCall;

/// <summary>Starts a typed module install operation after explicit consent.</summary>
public sealed record InstallModuleCall(
    [property: JsonRequired] ModuleInstallRequest Request,
    [property: JsonRequired] ConsentGrant Consent,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts one reviewed surface package install operation after explicit consent.</summary>
public sealed record InstallSurfacePackageCall(
    [property: JsonRequired] SurfaceInstallRequest Request,
    [property: JsonRequired] ConsentGrant Consent,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Starts one reviewed surface form submission operation after explicit consent.</summary>
public sealed record SubmitSurfaceFormCall(
    [property: JsonRequired] SurfaceFormRequest Request,
    [property: JsonRequired] ConsentGrant Consent,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Runs one reviewed effectful private surface exchange after explicit consent; the
/// result is returned directly and never persisted as an operation.</summary>
public sealed record SubmitSurfaceExchangeCall(
    [property: JsonRequired] SurfaceExchangeRequest Request,
    [property: JsonRequired] ConsentGrant Consent) : DaemonCall;

/// <summary>Plans one per-module, per-profile unsandboxed execution grant.</summary>
public sealed record PlanModuleUnsandboxedGrantCall(
    [property: JsonRequired] string ModuleId) : DaemonCall;

/// <summary>Starts one planned unsandboxed execution grant after explicit consent.</summary>
public sealed record GrantModuleUnsandboxedCall(
    [property: JsonRequired] string ModuleId,
    [property: JsonRequired] ConsentGrant Consent,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;

/// <summary>Plans one durable revocation of an unsandboxed execution grant.</summary>
public sealed record PlanModuleUnsandboxedRevokeCall(
    [property: JsonRequired] string ModuleId) : DaemonCall;

/// <summary>Starts one planned unsandboxed execution grant revocation after explicit consent.</summary>
public sealed record RevokeModuleUnsandboxedCall(
    [property: JsonRequired] string ModuleId,
    [property: JsonRequired] ConsentGrant Consent,
    [property: JsonRequired] string IdempotencyKey) : DaemonCall;
