using System.Text.Json.Serialization;
using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Protocol;

/// <summary>Closed server-to-client unary reply union. Errors travel in an Error frame; a
/// <see cref="StreamOpenedReply"/> acknowledges a stream-opening call on its unary correlation id
/// before events flow on the returned stream id.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
// Queries, plans and single-step replies.
[JsonDerivedType(typeof(OverviewReply), "overview")]
[JsonDerivedType(typeof(GameReply), "game")]
[JsonDerivedType(typeof(DoctorReportReply), "doctor-report")]
[JsonDerivedType(typeof(InstanceDiagnosticsReply), "instance-diagnostics")]
[JsonDerivedType(typeof(LastInstanceDiagnosticsReply), "last-instance-diagnostics")]
[JsonDerivedType(typeof(InstanceLogReply), "instance-log")]
[JsonDerivedType(typeof(TargetsPageReply), "targets-page")]
[JsonDerivedType(typeof(TargetReply), "target")]
[JsonDerivedType(typeof(EffectPlanReply), "effect-plan")]
[JsonDerivedType(typeof(CheckpointsPageReply), "checkpoints-page")]
[JsonDerivedType(typeof(LaunchPlanReply), "launch-plan")]
[JsonDerivedType(typeof(ContentProfilesPageReply), "content-profiles-page")]
[JsonDerivedType(typeof(ContentProfileReply), "content-profile")]
[JsonDerivedType(typeof(ContentSearchPageReply), "content-search-page")]
[JsonDerivedType(typeof(ContentPlanReply), "content-plan")]
[JsonDerivedType(typeof(DeploymentStateReply), "deployment-state")]
[JsonDerivedType(typeof(DeploymentPlanReply), "deployment-plan")]
[JsonDerivedType(typeof(DeploymentVerificationReply), "deployment-verification")]
[JsonDerivedType(typeof(PackGenerationsPageReply), "pack-generations-page")]
[JsonDerivedType(typeof(PackCheckReply), "pack-check")]
[JsonDerivedType(typeof(ContentUpdatesPageReply), "content-updates-page")]
[JsonDerivedType(typeof(ContentUpdatePolicyReply), "content-update-policy")]
[JsonDerivedType(typeof(AccountsReply), "accounts")]
[JsonDerivedType(typeof(AccountBindingsPageReply), "account-bindings-page")]
[JsonDerivedType(typeof(AccountBindingReply), "account-binding")]
[JsonDerivedType(typeof(SurfaceReply), "surface")]
[JsonDerivedType(typeof(SurfaceExchangeReply), "surface-exchange")]
[JsonDerivedType(typeof(OperationsPageReply), "operations-page")]
[JsonDerivedType(typeof(OperationSummaryReply), "operation-summary")]
[JsonDerivedType(typeof(CancelReply), "cancel")]
[JsonDerivedType(typeof(PromptAnswerReply), "prompt-answer")]
[JsonDerivedType(typeof(SettingsReply), "settings")]
[JsonDerivedType(typeof(SettingReply), "setting")]
[JsonDerivedType(typeof(LocalIdentityReply), "local-identity")]
[JsonDerivedType(typeof(ModulesReply), "modules")]
[JsonDerivedType(typeof(ModuleDetailReply), "module-detail")]
[JsonDerivedType(typeof(ModuleRegistryReply), "module-registry")]
[JsonDerivedType(typeof(ApplicationInstallTriggersReply), "application-install-triggers")]
[JsonDerivedType(typeof(ModuleInstallPlanReply), "module-install-plan")]
[JsonDerivedType(typeof(ModuleUnsandboxedPlanReply), "module-unsandboxed-plan")]
// Operation start, outcome and stream-open replies.
[JsonDerivedType(typeof(OperationStartedReply), "operation-started")]
[JsonDerivedType(typeof(OperationOutcomeReply), "operation-outcome")]
[JsonDerivedType(typeof(StreamOpenedReply), "stream-opened")]
// Daemon control replies (see DaemonControl.cs).
[JsonDerivedType(typeof(AcknowledgeResyncReply), "acknowledge-resync")]
[JsonDerivedType(typeof(StatusReply), "status")]
[JsonDerivedType(typeof(StopReply), "stop")]
[JsonDerivedType(typeof(DrainReply), "drain")]
[JsonDerivedType(typeof(ControlOkReply), "control-ok")]
[JsonDerivedType(typeof(ReloadReply), "reload")]
public abstract record DaemonReply;

/// <summary>Home overview snapshot reply.</summary>
public sealed record OverviewReply([property: JsonRequired] OverviewSnapshot Value) : DaemonReply;

/// <summary>Authoritative module-supplied surface after an edit.</summary>
public sealed record SurfaceReply([property: JsonRequired] ModuleSurface Value) : DaemonReply;

/// <summary>Short-lived direct result of one private surface exchange.</summary>
public sealed record SurfaceExchangeReply(
    [property: JsonRequired] SurfaceExchangeResult Result) : DaemonReply;

/// <summary>One installed game card reply.</summary>
public sealed record GameReply([property: JsonRequired] GameCard Value) : DaemonReply;

/// <summary>Doctor report reply.</summary>
public sealed record DoctorReportReply([property: JsonRequired] DoctorReport Value) : DaemonReply;

/// <summary>One bounded on-demand instance diagnostics report.</summary>
public sealed record InstanceDiagnosticsReply(
    [property: JsonRequired] InstanceDiagnosticsReport Value) : DaemonReply;

/// <summary>Persisted last-session diagnostics report, or null when none exists.</summary>
public sealed record LastInstanceDiagnosticsReply(InstanceDiagnosticsReport? Value) : DaemonReply;

/// <summary>One bounded redacted instance log tail.</summary>
public sealed record InstanceLogReply([property: JsonRequired] InstanceLogTail Value) : DaemonReply;

/// <summary>Bounded page of game targets.</summary>
public sealed record TargetsPageReply([property: JsonRequired] Page<GameTarget> Page) : DaemonReply;

/// <summary>One game target.</summary>
public sealed record TargetReply([property: JsonRequired] GameTarget Value) : DaemonReply;

/// <summary>Read-only effect plan reply shared by target, deployment, pack and update plans.</summary>
public sealed record EffectPlanReply([property: JsonRequired] EffectPlanView Plan) : DaemonReply;

/// <summary>Bounded page of target checkpoints.</summary>
public sealed record CheckpointsPageReply(
    [property: JsonRequired] Page<GameTargetCheckpoint> Page) : DaemonReply;

/// <summary>Read-only launch plan reply.</summary>
public sealed record LaunchPlanReply([property: JsonRequired] LaunchPlanView Plan) : DaemonReply;

/// <summary>Bounded page of installed content profiles.</summary>
public sealed record ContentProfilesPageReply(
    [property: JsonRequired] Page<ContentProfile> Page) : DaemonReply;

/// <summary>One content profile.</summary>
public sealed record ContentProfileReply([property: JsonRequired] ContentProfile Value) : DaemonReply;

/// <summary>Bounded page of content catalog packages.</summary>
public sealed record ContentSearchPageReply(
    [property: JsonRequired] Page<ContentPackage> Page) : DaemonReply;

/// <summary>Read-only content plan reply.</summary>
public sealed record ContentPlanReply([property: JsonRequired] ContentPlanView Plan) : DaemonReply;

/// <summary>One deployment state.</summary>
public sealed record DeploymentStateReply(
    [property: JsonRequired] ContentDeploymentState Value) : DaemonReply;

/// <summary>Read-only deployment plan reply.</summary>
public sealed record DeploymentPlanReply(
    [property: JsonRequired] ContentDeploymentPlanView Plan) : DaemonReply;

/// <summary>Deep deployment verification reply.</summary>
public sealed record DeploymentVerificationReply(
    [property: JsonRequired] LauncherContentDeploymentVerification Value) : DaemonReply;

/// <summary>Bounded page of content pack generations.</summary>
public sealed record PackGenerationsPageReply(
    [property: JsonRequired] Page<ContentPackGeneration> Page) : DaemonReply;

/// <summary>One pack transition check.</summary>
public sealed record PackCheckReply([property: JsonRequired] ContentPackCheck Value) : DaemonReply;

/// <summary>Bounded page of managed content update status.</summary>
public sealed record ContentUpdatesPageReply(
    [property: JsonRequired] Page<ContentUpdateStatus> Page) : DaemonReply;

/// <summary>One durable content update policy.</summary>
public sealed record ContentUpdatePolicyReply(
    [property: JsonRequired] ContentUpdatePolicy Value) : DaemonReply;

/// <summary>Non-secret accounts and providers snapshot.</summary>
public sealed record AccountsReply([property: JsonRequired] AccountsState Value) : DaemonReply;

/// <summary>Bounded page of consumer account bindings.</summary>
public sealed record AccountBindingsPageReply(
    [property: JsonRequired] Page<AccountBinding> Page) : DaemonReply;

/// <summary>One account binding.</summary>
public sealed record AccountBindingReply([property: JsonRequired] AccountBinding Value) : DaemonReply;

/// <summary>Bounded page of hosted operations.</summary>
public sealed record OperationsPageReply(
    [property: JsonRequired] Page<OperationSummary> Page) : DaemonReply;

/// <summary>One operation summary, or null when the id is unknown.</summary>
public sealed record OperationSummaryReply(OperationSummary? Value) : DaemonReply;

/// <summary>Typed cancellation result.</summary>
public sealed record CancelReply([property: JsonRequired] CancelResult Result) : DaemonReply;

/// <summary>Typed prompt answer result.</summary>
public sealed record PromptAnswerReply([property: JsonRequired] PromptAnswerResult Result) : DaemonReply;

/// <summary>All product settings snapshot.</summary>
public sealed record SettingsReply([property: JsonRequired] SettingsSnapshot Value) : DaemonReply;

/// <summary>One product setting.</summary>
public sealed record SettingReply([property: JsonRequired] SettingView Value) : DaemonReply;

/// <summary>Local identity, or null before first use.</summary>
public sealed record LocalIdentityReply(LocalIdentity? Value) : DaemonReply;

/// <summary>One bounded page of the installed module inventory, audit and optional health observation.</summary>
public sealed record ModulesReply([property: JsonRequired] ModulesPage Value) : DaemonReply;

/// <summary>One installed module's detail and audit observation.</summary>
public sealed record ModuleDetailReply([property: JsonRequired] ModuleDetail Value) : DaemonReply;

/// <summary>One bounded page of verified signed module registry offers and install/update comparison.</summary>
public sealed record ModuleRegistryReply(
    [property: JsonRequired] ModuleRegistryPage Value) : DaemonReply;

/// <summary>Bounded snapshot of detected closed application-install trigger ids.</summary>
public sealed record ApplicationInstallTriggersReply(
    [property: JsonRequired] ApplicationInstallTriggerSnapshot Value) : DaemonReply;

/// <summary>Read-only typed module install preflight and its resolved offer identity.</summary>
public sealed record ModuleInstallPlanReply(
    [property: JsonRequired] ModuleInstallPlanView Plan) : DaemonReply;

/// <summary>Read-only typed unsandboxed grant/revocation plan.</summary>
public sealed record ModuleUnsandboxedPlanReply(
    [property: JsonRequired] ModuleUnsandboxedPlanView Plan) : DaemonReply;

/// <summary>Acknowledgement of an operation start; <c>AlreadyRunning</c> is true when an existing
/// operation matched the idempotency key and fingerprint.</summary>
public sealed record OperationStartedReply(
    [property: JsonRequired] string OperationId,
    [property: JsonRequired] bool AlreadyRunning,
    [property: JsonRequired] OperationSummary Summary) : DaemonReply;

/// <summary>Non-generic operation outcome read: the typed value union carries the closed contract
/// payload inline rather than a JSON string.</summary>
public sealed record OperationOutcomeReply(
    [property: JsonRequired] bool Found,
    string? OperationId,
    [property: JsonRequired] OperationStatus Status,
    OperationResultContract? Contract,
    OperationResultValue? Value,
    ApiError? Error,
    [property: JsonRequired] IReadOnlyList<ApiDiagnostic> Diagnostics) : DaemonReply;

/// <summary>Unary acknowledgement of a stream-opening call with the server-assigned stream id.</summary>
public sealed record StreamOpenedReply([property: JsonRequired] uint StreamId) : DaemonReply;
