# Application/GUI API v0 — design proposal

Status: proposal for Phase 3 · Owner: rook · Read next: [cli-gui-roadmap.md](cli-gui-roadmap.md)

## Summary

Rook already has most of the domain behavior needed by a GUI, but it is split between reusable surface-neutral capabilities (`Re.Module.Contracts/Product/*`, `Re.Product`, `Re.Accounts`, `Re.Sharing`, workflows in `Re.Application`) and three CLI-shaped layers that must not cross the GUI API:

1. `ProductCommandResult` + flat `Fields` + `RichProductResult`/`PresentationView`/`FetchView` + `IProductOperations.ExecuteAsync(string, object, ...)` (`src/Re.Module.Contracts/Product/ProductContracts.cs:8,69,123,133,145`; `ProductPresentation.cs:11`; `FetchPresentation.cs`).
2. CLI payload views that embed argv/prose next actions (`LauncherNextCommand`, `LauncherGameView.Next`/`NextCommand`/`Steps[].Command`, `LauncherPlayView`, `ContentResolution.Next`, `ContentApplyResult.Next/NextCommand`, `GameUpdateCheck.ExternalCommand`) and game-specific presentation records in `Re.Product/LauncherSurfacePayloads.cs`.
3. Transport/command execution plumbing: `RunCommand`/`StartCommand` argv RPCs, `DaemonProtocol`/`DaemonFrame`/`DaemonCommandResult` (`src/Re.Application/Operations/DaemonProtocol.cs:120,179,195`), child `rl` command sessions (`src/Re.Application/Operations/CommandSessionHost.cs:74`), Flutter `payloads.g.dart`/`payload-schemas.json`, and `FakeLauncherGateway`.

**Recommendation for API v0:** keep platform screens on hand-written typed C# contracts in `Re.Product` (namespace `Re.Product.Api`) implemented by `Re.Application` services over existing workflows/registries; define a versioned facade `IApplicationApi` with snapshot queries, typed commands, plan/consent, an operation/event/prompt/cancel contract, and module operations driven by static descriptors + schema IR. The daemon hosts the same in-process facade over IPC; the desktop client implements the same interface as a proxy. Module-declared operations are descriptor/schema-driven (`QueryModuleOperations`/`InvokeReadOnly`/`StartModuleOperation`), with generated C# DTOs for first-party/official modules and generic schema forms for third-party modules; no GUI recompilation is required.

No files were edited.

---

## 1. Inventory: what is reusable, what is presentation/CLI-shaped

Note: physical files under `src/Re.Module.Contracts/Product/*` compile into namespace `Re.Product` and are type-forwarded by `src/Re.Product/TypeForwards.cs`.

### Reusable surface-neutral contracts and services

| Area | Existing type / seam | Location |
|---|---|---|
| Game status/targets | `IGameStatus`, `IGameStatusProvider`, `IGameStatusRegistry`, `GameStatus`, `GameCapabilities` | `src/Re.Module.Contracts/Product/GameStatus.cs:15,32,43`; `LauncherContract.cs:539` |
| Targets | `GameTarget`, `IGameTargetRegistry`, `IGameTargetSwitch`, `IGameTargetLifecycle`, `IGameTargetCheckpoints`, `GameTargetRules` | `src/Re.Module.Contracts/Product/GameTargets.cs:266`; `src/Re.Application/Product/GameTargetRegistry.cs:9` |
| Content/mods | `IContentGame`, `IContentApply`, `IContentEdit`, `ContentProfile`, `ContentEntry`, `ContentPackage`, `ContentQuery`, `ContentPlanRequest`, `ContentResolution`, `ContentApplyRequest/Result/Progress` | `src/Re.Module.Contracts/Product/ContentContracts.cs:224,467` |
| Deployment | `IContentDeployment`, `IContentDeploymentIngest`, `ContentDeploymentPlan` (plan hash), `State`, `Request`, `Result` | `src/Re.Module.Contracts/Product/ContentDeploymentContracts.cs:337,355` |
| Packs/updates | `IContentPackLifecycle`, `IContentUpdate`, `ContentUpdateWorkflow`, `ContentPackWorkflow`, `IContentUpdatePolicySettings` | `ContentUpdateContracts.cs:132,162`; `ContentPackContracts.cs:117`; `src/Re.Application/ContentUpdates/ContentUpdateWorkflow.cs:11`, `ContentPackWorkflow.cs:12` |
| Game installs | `IGameUpdate`, `IGameVerify`, `IGameVersions`, `IGameUpdateGate`, `GameUpdateCheck/Result/Progress`, `GameVerifyResult` | `src/Re.Module.Contracts/Product/GameUpdateContracts.cs:135,200`; `src/Re.Application/GameUpdates/GameUpdateWorkflow.cs:9` |
| Launch | `LaunchWorkflow`, `ApplicationLaunchRequest`, `LaunchPreview`, `ApplicationLaunchResult`, `LaunchRefusal`; gate types | `src/Re.Application/Launching/LaunchWorkflow.cs:14,72`; `LaunchModels.cs:20,42,51`; `ContentDeploymentRecoveryGate.cs:9` |
| Accounts | `AccountService`, `IAccountDirectory`, `IAccountSessionBroker`, `Account`, `AccountBinding`, `AccountHealth`, `IAccountProvider`, `IAccountRegistrar` | `src/Re.Accounts/AccountService.cs:8`; `Directory.cs:7,82`; `src/Re.Module.Contracts/Accounts/AccountModels.cs:16,45,89`; `ProviderContracts.cs:166`; `Registrar.cs:5` |
| Offline identity | `ILocalIdentities`, `OfflineIdentity`, `IOfflineIdentities` | `src/Re.Product/LocalIdentityContracts.cs:21`; `src/Re.Module.Contracts/Accounts/OfflineIdentityContracts.cs:16` |
| Modules | `ModuleCatalogStore/Projection`, `ModuleDescriptor`, `ModuleInventoryReadModelStore`, `ModuleRegistryLoader`, `ModuleTrustAudit`, `ModuleManifest` | `src/Re.Modules/ModuleCatalogStore.cs:143`; `ModuleCatalogDescriptor.cs:15`; `ModuleCatalogProjection.cs:9`; `ModuleInventoryReadModel.cs:68` (the former test-only `ModuleCatalogReadModel` was deleted 2026-12-16) |
| Operations | `OperationStatus`, `OperationProgress`, `OperationDiagnostic`, `OperationResult<T>`, `OperationPlan`, `OperationRunner`, `OperationSessionHost`, `OperationEventHub`, `IOperationLedger`, `OperationLedger`, `OperationTicket`, `OperationTerminal`; `ProductDoctor`/`DoctorReport` | `src/Re.Module.Contracts/Application/OperationModels.cs:32,40,56,68`; `OperationTerminal.cs:8`; `src/Re.Application/OperationPlan.cs:4`; `Execution/OperationRunner.cs`; `Operations/OperationSessionHost.cs:6,18,25`; `OperationEventHub.cs:21`; `OperationLedger.cs:19`; `Doctor/ProductDoctor.cs:19` |
| Settings | `ISettingsService`, `ProductSettingKeys`, `LauncherSettingView` | `src/Re.Product/ProductSettings.cs:6,32,64`; implementation currently `src/Re.LauncherHost/ProductSettingsService.cs:32` |
| Saves/captures/diagnostics/play | `ISaveGame`, `SaveSnapshotWorkflow`, `ICaptureSource`, `CaptureWorkflow`, `IDiagnostics`, `DiagnosticsWorkflow`, `IPlayStats`, `PlayStatsService` | `SaveContracts.cs:129`; `Saving/SaveSnapshotWorkflow.cs:65`; `CaptureContracts.cs:82`; `Captures/CaptureWorkflow.cs:13`; `DiagnosticContracts.cs:150`; `Diagnostics/DiagnosticsWorkflow.cs:10`; `PlayStats.cs:185`; `Play/PlayStatsService.cs:93` |
| Sharing | `ShareManager`/`ShareCodec`/`ShareStore`, `IShareGame`, sharing contracts, mostly reusable `LauncherShare*View` records | `src/Re.Sharing/*`; `src/Re.Module.Contracts/Product/SharingContracts.cs`; `src/Re.Product/SharingPayloads.cs:6-125` |
| Library | `LocalGame`, `LocalGameStatus`, `ILibraryRecipeAuthority`, `ILibraryMetadataProvider`, `ILibraryImportSource`, `ICompatibilityRuntime` | `src/Re.Product/Library/LibraryModels.cs:11,126,178`; `LibraryRecipeAuthority.cs:8`; `LibraryExtensionContracts.cs:30,60`; `LibraryCompatibility.cs:15` |
| Notifications/events | `GameStatusRegistry.Revision/Changed`; operation event hub replay/sequence semantics | `src/Re.Application/Product/GameStatusRegistry.cs:8`; `OperationEventHub.cs:21` |

### Presentation/CLI-shaped — do not let these cross the GUI API

- `IProductOperations` string/object dispatch, `ProductCommandResult.Fields`, `RichProductResult`, `ProductCommand<,>`, `ProductError.Next`, `ProductPresentation`, `FetchPresentation`/`FetchView`: `src/Re.Module.Contracts/Product/ProductContracts.cs:8,69,123,133,145`; `ProductPresentation.cs:11`; `FetchPresentation.cs`.
- CLI payload views and argv/prose handoffs in `LauncherContract.cs`: `LauncherNextCommand` `:112`, `LauncherGameView` (`Summary`, `Next`, `NextCommand`, `Steps[].Command`) `:169`, `LauncherStepView` `:59`, `LauncherPlayView` `:405`, `LauncherInstallPlanView`/`LauncherPlanStageView` `:459,468`, `LauncherMod*` `:428-453`, `LauncherOperationView` `:453`, `LauncherDoctorView`/`LauncherDoctorDiagnosticView` `:259,277`, `LauncherDaemonStatusView` `:44`, `LauncherAccountList` `:32`, `LauncherGameList` `:236`.
- Game-specific payload records in `src/Re.Product/LauncherSurfacePayloads.cs:5-213` (`LauncherJavaRuntimeView`, `LauncherPackView`, `LauncherSnapshotView`, `LauncherOperationListView`, etc.) — move to game-module/generated contracts or platform domain equivalents.
- `ContentResolution.Next`, `ContentApplyResult.Next/NextCommand` (`ContentContracts.cs:424?`), `GameUpdateCheck.ExternalCommand` (`GameUpdateContracts.cs:74?`).
- `LauncherCommandCatalog`/`LauncherCommandView`/`LauncherCommandParamView` (CLI argv descriptors): `src/Re.Product/LauncherCommandCatalog.cs:6-30`.
- Passive/presentation plumbing now lives in `Re.LauncherHost` (`PassiveHost`, `PassiveLibraryRead`, `CommandSurfaceReadModel`, `PlatformStatusReadModel`, `StaticReadModelStore`, `ActiveCompositionCapture`) with shared compatibility validation; `LauncherGuide` moved to `Re.Cli` (Phase 0/S1).
- Adapters that directly produce fields/presentation and encode CLI command semantics: `ContentOperationsAdapter` (`src/Re.Cli.App/ContentProductPlugin.cs:197,221`, `ContentDeploymentOperations.cs:9`), `OverviewProductPlugin` (`OverviewProductPlugin.cs:14,188`), `DaemonOperationsAdapter` (`DaemonProductPlugin.cs:39`), `DiagnosticOperationsAdapter`, `CaptureOperationsAdapter`, `SaveOperationsAdapter`, `AccountOperationsAdapter` (`modules/Re.Module.Accounts/AccountOperationsAdapter.cs`).
- Module management interface `IModuleManagement : IProductOperations` and payload records `ModuleListView`/`ModuleShowView`/`ModuleAuditView` (`src/Re.Modules/ModuleDeployment.cs:53`; `Management/ModuleManagementPlugin.cs:707,720,745`), `ModuleRegistryView`/`ModuleInstallView` (`ModuleManagementOperations.cs:2737,2804`) — internal/CLI-shaped today; split typed service methods from presenters and promote public DTOs.
- CLI/transport/command plumbing: `RunCommand`/`StartCommand`, `DaemonProtocol`/`DaemonFrame`/`DaemonCommandResult` stringified payloads, `CommandSessionHost`, `RespectAdapter`, `ReCliApplication`; the composition root and passive router now live in `Re.LauncherHost`; Rust gRPC `protocol/rook/v1/launcher.proto` (argv RPCs, `payload_json`/`data_json` strings).
- Flutter-only duplicates/fakes: `apps/desktop/lib/src/domain/payloads.g.dart`, `domain/overview.dart`, `domain/library.dart`, `backend/fake_launcher_gateway.dart:13`, `backend/grpc_launcher_gateway.dart:110`, tolerant raw-map decoding.

---

## 2. Application/GUI API v0 design

### Placement and common types

Contracts: `Re.Product` namespace `Re.Product.Api` (hand-written canonical records + source-generated JSON contexts for platform contracts; generated types for module/cross-surface schemas). Implementation: `Re.Application` namespace `Re.Application.Api` over existing workflows/registries. CLI and daemon are transport/presenter adapters over the same facade.

```csharp
namespace Re.Product.Api;

public static class ApplicationApiVersion { public const int Major = 1; public const int Minor = 0; }

public sealed record PageRequest(int Limit = 50, string? Cursor = null);
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor = null, string? Generation = null);

public enum ApiSeverity { Info, Warning, Error }
public sealed record ApiDiagnostic(
    string Code, ApiSeverity Severity, string Message,
    string? Hint = null,
    IReadOnlyDictionary<string, string>? Details = null,
    IReadOnlyList<NextAction>? Actions = null);
public sealed record NextAction(string Kind, string? Subject = null, string? OperationId = null,
    IReadOnlyDictionary<string, string>? Parameters = null); // typed intent, NEVER argv/prose

public sealed record ApiError(
    string Code, string Message,
    IReadOnlyDictionary<string, string>? Details = null,
    IReadOnlyList<ApiDiagnostic>? Diagnostics = null);
public sealed class ApiException(ApiError error) : Exception(error.Message)
{ public ApiError Error { get; } = error; }

public enum EffectKind { Read, Write, Delete, Network, Process, Secret, Prompt }
public sealed record Effect(EffectKind Kind, string Scope, string? Detail = null);
public sealed record ConsentGrant(
    string? PlanId, string? PlanHash, IReadOnlySet<EffectKind> Granted);
public sealed record EffectPlanView(
    string PlanId, string PlanHash, bool CanApply,
    IReadOnlyList<Effect> Effects, IReadOnlyList<EffectKind> RequiredGrants,
    IReadOnlyList<ApiDiagnostic> Diagnostics);
```

All host-owned list queries use `PageRequest`/`Page<T>`. Cursors are opaque, bound to the query/filter and catalog/data generation, and fail with typed `query.stale-cursor`/`query.invalid-cursor` errors carrying the current generation. External catalog search may keep provider page numbers internally but exposes a cursor bound to the query digest/game/instance/source.

### Error/diagnostic shape

- Every refusal maps existing stable exception codes to `ApiError.Code` without collapsing to `command.failed` (e.g. `ContentCapabilityException`, `ContentDeploymentErrorCodes`, `GameTargetErrorCodes`, `ContentUpdateErrorCodes`, `GameUpdateErrorCodes`, `ProductSettingException`, `AccountProviderException`).
- `ApiError.Details` is structured, non-secret evidence; `Diagnostics` carries per-probe/per-field/per-item findings (`Code`, severity, message, hint, details, optional typed action). Field-validation details include `path` (schema JSON pointer) for module operations.
- No `Next` argv/prose and no rendered labels as machine data. Values are typed tokens/enums; display text can be carried as display-only `Detail`/`Title` but screens branch only on codes/tokens.
- Secrets never appear in errors, events, payloads, logs, or history; secret prompt answers are marked and redacted.
- In C# in-process and IPC calls, refusals throw `ApiException`; domain outcomes such as "verify found drift" or "plan cannot apply" remain normal typed results.

### Consent / effects / preflight

- All effectful operations declare their effects in contracts/descriptors (`Effect` list). Multi-step/irreversible operations expose a read-only **plan** query first (or run a descriptor-named preflight operation) returning a plan bound to inputs + resolved closure + state generation: `PlanId`, `PlanHash`, `CanApply`, domain details, effects, required grants, diagnostics.
- Apply commands take `ConsentGrant` instead of `--yes`/`Confirmed` flags. The host re-plans under the instance/module lock and rejects missing grants, missing/empty hashes, or changed plans with `consent.required` / `consent.plan-mismatch` before any effect. UI consent is never authorization; host policy enforces declared effects and trust.
- Replace `ContentDeploymentRequest.Confirmed` / `ContentApplyRequest.Confirmed/AllowDownload` / `GameUpdateRequest.Confirmed/AllowDownload` in the API layer with grants mapped to those internal requests; keep existing contract booleans only inside module-facing workflow adapters.
- Previews reuse existing plans where available: `ContentDeploymentPlan.PlanHash`, `SharePreview.PlanId`, `LaunchPreview.Effects/Consent` (add a preview hash/plan id), and new content-install/module-install plans. `LauncherSharePreviewView.PlanId` (`SharingPayloads.cs:111`) is the existing pattern; skip ids become typed `ShareImportCommand.SkipFileIds`, never `--skip`.

### Events and subscriptions

Separate two streams with clear guarantees:

1. **Operation stream** (per-operation monotonic sequence, exact replay from bounded history, live tail):
```csharp
public abstract record OperationEvent(string OperationId, long Sequence, DateTimeOffset At);
public sealed record OperationProgressEvent(string OperationId, long Sequence, DateTimeOffset At,
    OperationProgress Progress) : OperationEvent(OperationId, Sequence, At);
public sealed record OperationLogEvent(string OperationId, long Sequence, DateTimeOffset At,
    string Level, string Message) : OperationEvent(OperationId, Sequence, At);
public sealed record OperationPromptEvent(string OperationId, long Sequence, DateTimeOffset At,
    OperationPrompt Prompt) : OperationEvent(OperationId, Sequence, At);
public sealed record OperationFinishedEvent(string OperationId, long Sequence, DateTimeOffset At,
    OperationStatus Status, string? Summary, ApiError? Error,
    OperationPayload? Result) : OperationEvent(OperationId, Sequence, At);

public sealed record OperationPayload(string SchemaRef, string SchemaDigest, JsonElement Data);
```
`OperationPrompt`:
```csharp
public enum PromptKind { Confirm, Select, Text, Secret, OpenUrl, Show }
public sealed record OperationPrompt(
    string PromptId, PromptKind Kind, string Label,
    string? DefaultText = null, bool DefaultConfirmed = false,
    IReadOnlyList<PromptOption>? Options = null, int? DefaultIndex = null,
    IReadOnlyList<string>? Lines = null, bool RequiresAnswer = true);
public sealed record PromptAnswer(
    string PromptId, bool? Confirmed = null, string? Text = null, int? SelectedIndex = null);
```
`Show`/`OpenUrl` are informational (`RequiresAnswer=false`); `Secret` is obscured and redacted. Prompt answers are validated against operation id + prompt id; stale prompt/finished operation refusal is explicit. Attach replays pending prompt events and prior logs/progress; terminal frame survives subscriber backpressure.

2. **State/catalog stream** (revision/generation based, coalescible, no unlimited replay):
```csharp
public abstract record StateEvent(long Revision, DateTimeOffset At);
public sealed record DomainChangedEvent(long Revision, DateTimeOffset At,
    string Domain, string? GameId = null, string? InstanceId = null,
    string? TargetId = null, string? OperationId = null,
    IReadOnlyList<ApiDiagnostic>? Diagnostics = null) : StateEvent(Revision, At);
public sealed record CatalogChangedEvent(long Revision, DateTimeOffset At,
    string CatalogGeneration, string CatalogDigest, string TrustMode,
    string ModuleContractVersion, IReadOnlyList<string> ChangedModules) : StateEvent(Revision, At);
public sealed record ResyncRequiredEvent(long Revision, DateTimeOffset At, string Reason) : StateEvent(Revision, At);
public sealed record StateCursor(long Revision, string? CatalogGeneration);
```
Every snapshot query returns `CatalogGeneration`/`StateRevision` (embed in envelope or snapshot record). `WatchStateAsync(StateCursor, filter)` streams changes after the cursor; if the cursor is older than retained history or bound to an old catalog generation, the host emits `ResyncRequired` and the client re-queries snapshots. Clients invalidate caches by domain/game/instance and generation, never by `lastCommand.hashCode`.

### P0 domain APIs

Typed sub-interfaces composed into `IApplicationApi` (all methods take `CancellationToken`):

```csharp
public interface IApplicationApi :
    IOverviewApi, IGamesApi, IContentApi, IAccountsApi,
    IModulesApi, IOperationsApi, ISettingsApi {
    IAsyncEnumerable<StateEvent> WatchStateAsync(StateCursor cursor, StateQuery? filter, CancellationToken ct = default);
}
```

**Overview/status**
```csharp
public sealed record OverviewQuery(bool IncludeAccounts = true, bool IncludeStats = true);
public sealed record OverviewSnapshot(
    IReadOnlyList<GameCard> Games,
    IReadOnlyList<AccountSummary>? Accounts,
    string? SelectedAccountId,
    string CatalogGeneration, long StateRevision, DateTimeOffset ObservedAt,
    IReadOnlyList<ApiDiagnostic> Diagnostics);

Task<OverviewSnapshot> GetOverviewAsync(OverviewQuery? query = null, CancellationToken ct = default);
Task<GameCard> GetGameAsync(string gameId, CancellationToken ct = default);
Task<DoctorReport> GetDoctorReportAsync(CancellationToken ct = default);
```
`GameCard` reuses `LauncherGameView` semantics minus CLI fields: `GameId`, `DisplayName`, `Ready`, optional display `Summary`, `InstallState`/`InstallDetail`/`InstallEvidence`, `Capabilities`, `Image`, `SelectedInstanceId`/`SelectedAccountId`/`SelectedSubject`/`SelectedIdentity`, `Targets`, `Instances`, `Facts`, `Stats`, `OwningStore`, `Source`, `Kind`, `ExternalIdentity`, `UnavailableReason` diagnostic. Replace `Next`/`NextCommand`/`Steps[].Command` with typed `NextAction?` and `ReadinessStep { Key, Label, Done, Action? }`. Reuse `GameStatusProjection` logic but move its platform projection out of `Re.Cli/Commands/PlatformStatusCommand.cs:240` into `Re.Application`/contracts. `GetDoctorReportAsync` returns existing `DoctorReport`/`DoctorDiagnostic` (`src/Re.Module.Contracts/Application/Doctor/DoctorModels.cs:183,199,215`) instead of duplicate `LauncherDoctorView`.

**Games/instances**
```csharp
public sealed record TargetsQuery(string? GameId = null, GameTargetKind? Kind = null,
    string? Capability = null, PageRequest? Page = null);

Task<Page<GameTarget>> QueryTargetsAsync(TargetsQuery query, CancellationToken ct = default);
Task<GameTarget> GetTargetAsync(string gameId, string targetId, CancellationToken ct = default);
Task<EffectPlanView> PlanTargetSwitchAsync(string gameId, string targetId, CancellationToken ct = default);
Task<OperationHandle<GameTarget>> SelectTargetAsync(TargetSelectCommand cmd, CancellationToken ct = default);
Task<OperationHandle<GameTarget>> CreateTargetAsync(GameTargetCreateCommand cmd, ConsentGrant? consent, CancellationToken ct = default);
Task<OperationHandle<GameTarget>> DeleteTargetAsync(GameTargetDeleteCommand cmd, ConsentGrant consent, CancellationToken ct = default);

Task<Page<GameTargetCheckpoint>> QueryCheckpointsAsync(CheckpointQuery query, CancellationToken ct = default);
Task<OperationHandle<GameTargetCheckpoint>> CreateCheckpointAsync(...);
Task<OperationHandle<GameTargetCheckpointRestore>> RestoreCheckpointAsync(...);

public sealed record LaunchCommand(string GameId, string TargetId, string? IdentityId = null,
    string? Executable = null, bool Offline = false, string? ServerAddress = null, ushort? ServerPort = null);
Task<LaunchPlanView> PreviewLaunchAsync(LaunchCommand command, CancellationToken ct = default);
Task<OperationHandle<ApplicationLaunchResult>> LaunchAsync(LaunchCommand command,
    ConsentGrant consent, CancellationToken ct = default);
```
`LaunchPlanView` wraps existing `LaunchPreview` (source, subject, description, effects, consent) with `PlanId`/`PlanHash`. Game-specific instance create/configure/install/repair remain module operations unless a platform-wide workflow exists (reconciliation workflow can be wrapped as typed install/repair plan+apply over target subjects). The client composes play flows (account → install plan/apply → launch) from typed calls; drop `LauncherPlayView`.

**Content/mods plan + apply + consent**
```csharp
public sealed record ContentProfilesQuery(string? GameId = null, string? InstanceId = null,
    string? Kind = null, bool IncludeDisabled = true, PageRequest? Page = null);
Task<Page<ContentProfile>> QueryContentProfilesAsync(ContentProfilesQuery query, CancellationToken ct = default);
Task<ContentProfile> GetContentProfileAsync(string gameId, string instanceId, CancellationToken ct = default);
Task<Page<ContentPackage>> SearchContentAsync(ContentSearchQuery query, CancellationToken ct = default);
Task<ContentPlanView> PlanContentAsync(ContentPlanRequest request, CancellationToken ct = default);
Task<OperationHandle<ContentApplyResult>> ApplyContentAsync(ContentApplyCommand cmd, CancellationToken ct = default);
Task<ContentProfile> SetContentEnabledAsync(ContentToggleCommand cmd, CancellationToken ct = default);
Task<ContentProfile> ReorderContentAsync(ContentOrderCommand cmd, CancellationToken ct = default);
Task<ContentProfile> SortContentAsync(ContentSortCommand cmd, CancellationToken ct = default);

Task<ContentDeploymentState> GetDeploymentStateAsync(DeploymentQuery query, CancellationToken ct = default);
Task<ContentDeploymentPlan> PlanDeploymentAsync(DeploymentPlanQuery query, CancellationToken ct = default);
Task<OperationHandle<ContentDeploymentResult>> ApplyDeploymentAsync(DeploymentApplyCommand cmd, CancellationToken ct = default);
Task<LauncherContentDeploymentVerification> VerifyDeploymentAsync(DeploymentQuery query, CancellationToken ct = default);
Task<OperationHandle<ContentDeploymentIngestResult>> IngestDeploymentAsync(DeploymentIngestCommand cmd, CancellationToken ct = default);
Task<OperationHandle<ContentDeploymentResult>> PurgeDeploymentAsync(DeploymentPurgeCommand cmd, CancellationToken ct = default);

Task<Page<ContentPackGeneration>> QueryPackGenerationsAsync(PackQuery query, CancellationToken ct = default);
Task<ContentPackCheck> CheckPackAsync(...);
Task<OperationHandle<ContentPackResult>> PinPackAsync/ApplyPackAsync/RollbackPackAsync(...);

Task<Page<ContentUpdateStatus>> QueryContentUpdatesAsync(ContentUpdatesQuery query, CancellationToken ct = default);
Task<ContentUpdatePolicy> SetContentUpdatePolicyAsync(string gameId, ContentUpdatePolicy policy, CancellationToken ct = default);
Task<OperationHandle<ContentUpdateResult>> ApplyContentUpdateAsync(ContentUpdateApplyCommand cmd, CancellationToken ct = default);
```
`ContentPlanView` includes `PlanId`, `PlanHash`, `CanApply`, `Packages`, `Conflicts`, `Warnings`, `Sources`, `Effects` (`Network`, `Write`), required grants. `ContentApplyCommand` carries selections/policy + `ConsentGrant`. `ContentDeploymentPlan` already gives `PlanHash`, `CanApply`, operations/conflicts; apply carries `PlanHash` + `ConsentGrant` instead of `Confirmed`. Edits carry `ConsentGrant` with `Write` granted (planless grants allowed only for single-step mutations; host validates declared effects).

**Accounts + bindings**
```csharp
public sealed record AccountsQuery(bool IncludeBindings = false, string? ConsumerId = null);
public sealed record AccountsState(
    IReadOnlyList<AccountSummary> Accounts, IReadOnlyList<AccountProviderInfo> Providers,
    string? SelectedAccountId, IReadOnlyList<AccountBinding>? Bindings);

Task<AccountsState> QueryAccountsAsync(AccountsQuery? query = null, CancellationToken ct = default);
Task<Page<AccountBinding>> QueryAccountBindingsAsync(string? consumerId = null, PageRequest? page = null, CancellationToken ct = default);
Task<AccountBinding> SetAccountBindingAsync(string consumerId, string? accountId, CancellationToken ct = default);
Task<OperationHandle<AccountLoginOutcome>> StartLoginAsync(AccountLoginCommand cmd, CancellationToken ct = default);
Task<OperationHandle<AccountRefreshOutcome>> RefreshAccountAsync(string accountId, CancellationToken ct = default);
Task<OperationHandle<AccountSummary>> RemoveAccountAsync(string accountId, ConsentGrant consent, CancellationToken ct = default);
```
Reuse `Account` but expose non-secret projection `AccountSummary` (id, provider, username, profile id/profiles, offline, selected, expiry, health) — never `CredentialHandle` (`AccountModels.cs:16` has `CredentialHandle`). Merge `LauncherAccountView`/`LauncherAccountList` into this. Login is an operation with prompts: `OpenUrl`/`Show` for device-code/browser challenge, `Text`/`Secret`/`Select` for credentials/capability (`AccountChallenge` at `ProviderContracts.cs:23` stays module-facing). Use existing `IAccountDirectory.SelectAsync` (`Directory.cs:7`) and `AccountService.AddAsync/RefreshAsync`; add explicit unbind/clear semantics if missing.

**Modules + registry**
```csharp
Task<ModuleCatalogView> GetModuleCatalogAsync(ModulesQuery? query = null, CancellationToken ct = default);
Task<Page<ModuleSummary>> QueryModulesAsync(ModulesQuery query, CancellationToken ct = default);
Task<ModuleDetail> GetModuleAsync(string moduleId, CancellationToken ct = default);
Task<ModuleAudit> AuditModulesAsync(ModuleAuditQuery? query = null, CancellationToken ct = default);
Task<ModuleRegistryView> QueryRegistryAsync(RegistryQuery query, CancellationToken ct = default);

Task<ModuleInstallPlanView> PlanModuleInstallAsync(ModuleInstallCommand cmd, CancellationToken ct = default);
Task<OperationHandle<ModuleInstallResult>> InstallModuleAsync(ModuleInstallCommand cmd, ConsentGrant consent, CancellationToken ct = default);
Task<OperationHandle<ModuleUpdateResult>> UpdateModuleAsync(ModuleUpdateCommand cmd, ConsentGrant consent, CancellationToken ct = default);
Task<OperationHandle<ModuleRollbackResult>> RollbackModuleAsync(string moduleId, ConsentGrant consent, CancellationToken ct = default);
Task<OperationHandle<ModuleRemoveResult>> RemoveModuleAsync(string moduleId, ConsentGrant consent, CancellationToken ct = default);
Task<OperationHandle<ModuleRegistryUpdateResult>> UpdateRegistryModulesAsync(RegistryUpdateCommand cmd, ConsentGrant consent, CancellationToken ct = default);
```
`ModuleSummary` merges `ModuleListEntry`/`ModuleAuditEntry` (id, version, kind, distribution, execution, origin, root, verification, signed, permissions, settings, capabilities, games, error), `ModuleDetail` includes games/manifest/diagnostics; `ModuleAudit` has structured findings/errors rather than string lists. `ModuleRegistryEntryView`/`ModuleRegistryView` (`ModuleManagementOperations.cs:2774,2804`) are close to reusable; promote to public contracts and page them. `ModuleInstallPlanView` resolves dependencies/optional selections and returns exact packages, trust evidence, permissions/capabilities, warnings, effects (`Network`, `Write`, `Delete`), and plan hash. Authoring commands (`module new`, `schema`, `pack`, `check`, `index verify/install`) stay CLI/tooling, not GUI API. Module list/audit passive rendering currently in `ModuleInventoryPresentation.cs` remains CLI-only; typed service wraps `ModuleManagementOperations` internals.

**Operations/progress/prompts/cancel**
```csharp
public sealed record OperationSummary(
    string OperationId, string Title, string Kind, OperationStatus Status,
    double Fraction, string? Stage, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt,
    long LastSequence, string? GameId = null, string? TargetId = null,
    string? ModuleId = null, bool Recoverable = false);
public sealed record OperationHandle<T>(
    string OperationId, bool AlreadyRunning,
    Task<OperationResult<T>> Completion,
    Func<long, CancellationToken, IAsyncEnumerable<OperationEvent>> Watch);
public sealed record OperationsQuery(OperationStatus? Status = null, string? GameId = null,
    string? ModuleId = null, bool IncludeFinished = true, PageRequest? Page = null);

Task<Page<OperationSummary>> QueryOperationsAsync(OperationsQuery query, CancellationToken ct = default);
Task<OperationSummary?> GetOperationAsync(string operationId, CancellationToken ct = default);
IAsyncEnumerable<OperationEvent> WatchOperationAsync(string operationId, long afterSequence, CancellationToken ct = default);
Task<CancelResult> CancelOperationAsync(string operationId, CancellationToken ct = default);
Task<PromptAnswerResult> AnswerPromptAsync(string operationId, PromptAnswer answer, CancellationToken ct = default);
```
`OperationHandle<T>` is a host-side class/proxy, not a wire DTO: in-process it returns an existing session ticket; the IPC client implements `.Completion` by watching events until `Finished` and deserializing the typed result. Cancellation is cooperative; `CancelResult { Accepted, Code?, Message? }`; terminal status is `Canceled` after cleanup or `RecoveryRequired` if cleanup fails. Operation ledger/recovery semantics (`OperationLedger.cs:19`, `DaemonRecovery.cs`, `OperationEventHub` bounded history/drop-oldest with visible sequence gaps) are preserved; a sequence gap triggers `GetOperationAsync`/re-attach and explicit resync if history is unavailable.

**Settings**
```csharp
public sealed record SettingValueKind { String, Bool, Enum, Url } // renders correct control
Task<SettingsSnapshot> GetSettingsAsync(CancellationToken ct = default);
Task<SettingView> GetSettingAsync(string key, CancellationToken ct = default);
Task<SettingView> SetSettingAsync(string key, string value, CancellationToken ct = default);
Task<LocalIdentity?> GetLocalIdentityAsync(CancellationToken ct = default);
Task<LocalIdentity> RenameLocalIdentityAsync(string displayName, CancellationToken ct = default);
Task<LauncherUpdateView> CheckLauncherUpdateAsync(UpdateTarget target, CancellationToken ct = default);
Task<OperationHandle<LauncherUpdateApplyView>> ApplyLauncherUpdateAsync(UpdateTarget target, ConsentGrant consent, CancellationToken ct = default);
Task<LauncherUpdateApplyView?> RollbackLauncherUpdateAsync(UpdateTarget target, CancellationToken ct = default);
```
`SettingView` extends `LauncherSettingView` with `ValueKind`/control hint and keeps `Key`, effective `Value`, `Source` (`environment|store|default`), `Default`, `Description`, `Allowed`. Changing trust mode bumps catalog revision and emits `CatalogChanged` (existing `ProductSettingsService.SetAsync` already bumps `ProductCatalogRevision`/writes read model at `src/Re.LauncherHost/ProductSettingsService.cs`). Appearance assets (`asset current/list/apply`) are desktop presentation, not core product API.

### Pagination/filtering summary

- Targets: filter game/kind/capability; cursor.
- Content profiles: filter game/instance/kind/includeDisabled; profiles embed entries; content search cursor bound to query/game/version/loader/source/kind.
- Accounts/bindings: consumer filter; page bindings (accounts list small, still `Page` for consistency).
- Modules: prefix/kind/origin/health; cursor bound to catalog generation/digest (define cursor design against `ModuleCatalogStore`/`ModuleInventoryReadModel`; the former `ModuleCatalogReadModel` was deleted as dead code). Registry: source/installed/kind/prefix. Audit: summary + findings bounded/pageable; passive snapshot precomputed for scale.
- Operations: status/kind/game/module/since; cursor keyed by `(startedAt, operationId)`; retained history bounded.
- Play sessions/stats, library, sharing revisions: cursor-based with limit cap; keep provider search pagination encoded in cursor.
- Snapshots (`Overview`, module catalog, settings) are generation/revision-stamped rather than paged.

### Versioning

- One platform API major (`ApplicationApiVersion.Major = 1`); additive optional fields within a major; breaking changes bump major and reject in handshake. Handshake `HelloResponse` carries API major/minor, daemon version, module contract version, catalog generation/digest, trust mode.
- Cross-surface/module contracts carry owner/name/major + exact schema digest; host/client validate digest and reject narrowing/reinterpretation (ADR 0003).
- Snapshots/read models use the shared compatibility validator (scope, product build, module-contract version, trust mode, catalog generation); cursors bind generation/digest; bundle seed only when no catalog state.
- No global `schemaVersion` on an envelope and no `payload_json`/`data_json` stringification; typed records are serialized once, dynamic module data uses `{ schemaRef, schemaDigest, data: JsonElement }` or generated C# types.

---

## 3. Module operation model (schema-driven, no GUI recompilation)

Reuse the direction in `docs/adr/0003-generated-contract-and-descriptors.md` and the schema IR in `tools/Re.ContractGen/ContractSchema.cs:44,54,79` (`Operation`, `ContractSchema`, effects vocabulary `pure/read/write/network/process/secret/prompt`, limits). Extend/wrap that IR with closed type support needed by real operations (records, enums, bool/int/string/bytes, bounded lists, optional, tagged results, opaque/file refs, dictionary facts) and a canonical emitter shared with descriptor signing.

**Descriptor**
```csharp
public sealed record ModuleOperationDescriptor(
    string OperationId,           // stable owner/name[@major]; CLI route is separate
    string OwnerModuleId,
    string Title, string? Summary, string? Group, int Order,
    string InputType, string OutputType,
    string SchemaRef, string SchemaDigest,
    IReadOnlyList<EffectKind> Effects,
    IReadOnlyList<string> TargetCapabilities,   // game/target/instance/none
    OperationExecutionKind Execution,           // ReadOnly | Standard | LongRunning | ExternalHandoff
    string? PreflightOperationId,
    bool SupportsCancel,
    OperationLimits Limits,
    IReadOnlyList<string> RequiredPermissions);
```
Build-time declaration/source generator (replacing runtime reflection `CommandDeclarationBuilder` and `[Payload]` scanning) emits this descriptor + schema IR from `[Command]`/payload declarations; Stage 3 packages them in signed manifest/package descriptors. Host catalog projection reads descriptors without loading module code and publishes a catalog-generation-bound operation read model, alongside the CLI command snapshot.

**Generic API**
```csharp
Task<Page<ModuleOperationView>> QueryModuleOperationsAsync(ModuleOperationsQuery query, CancellationToken ct = default);
Task<ModuleOperationSchemaView> GetModuleOperationSchemaAsync(string operationId, CancellationToken ct = default);
Task<ModuleOperationResult> InvokeModuleOperationAsync(string operationId, ModuleOperationInput input, CancellationToken ct = default);
Task<OperationHandle<ModuleOperationResult>> StartModuleOperationAsync(
    string operationId, ModuleOperationInput input, ConsentGrant? consent, CancellationToken ct = default);

public sealed record ModuleOperationInput(string SchemaRef, string SchemaDigest, JsonElement Data);
public sealed record ModuleOperationResult(string SchemaRef, string SchemaDigest, JsonElement Data);
public sealed record ModuleOperationSchemaView(ContractSchema Schema, string Digest); // served as JSON Schema + IR
```
- Query filters: `OwnerModuleId`, `GameId`/`TargetId` capability, `Group`, `Effect`, `Execution`, `PageRequest`; results come from static catalog snapshot (generation bound), no assembly load. Invocation validates input against schema, dispatches to the host generation (trusted in-process or isolated worker/broker via the same generated handler/validator path), validates output schema, and streams logs/progress/prompts/results through the operation stream.
- Preflight: descriptor names `PreflightOperationId` (read-only). Its output schema must be compatible with the standard `EffectPlanView` envelope plus a `Payload` schema ref; host validates plan shape, effects/required grants, and binds `PlanId`/`PlanHash` to input + plan output + generation. Apply/start requires `ConsentGrant` matching that plan. Host-side effect enforcement uses descriptor effects, not module claims or UI state.
- Official/first-party clients may generate typed C# wrappers from the same schema IR via extended `Re.ContractGen` C# target (from `tools/Re.ContractGen/CSharpContractGenerator.cs:9`-style generator, making generated types public/shared). Third-party modules ship only descriptor+schema; Avalonia’s generic operation form renders controls from schema (boolean checkbox, enum picker, int/string ranges, file picker for bytes/file refs, list editor, optional, confirmation for prompts/secret), shows declared effects/permissions/trust warning, runs preflight, collects consent, starts the op, and renders progress/prompt/log/terminal diagnostics. Unknown/incompatible major or digest is refused. No CLR types, live handles, callbacks, or reflection cross the seam (`InProcessOnly` remains release-member-only).
- Existing `[Command]` declarations become descriptors at build time; CLI `rl` continues to generate argv routes/help from the same declarations, while GUI uses operation descriptors/typed API. Dynamic in-process command contributions are not passively discoverable: policy decision from Phase 0 applies (mark `in-process-only` and keep them out of GUI catalog/raw tools, or require descriptors for GUI visibility).

---

## 4. Migration map

### CLI product plugins → API

| Plugin / current file | Current role | Target API | Drop / merge |
|---|---|---|---|
| `OverviewProductPlugin.cs:14,188` | `re.platform/overview`, `LauncherOverview` + `RichProductResult` | `GetOverviewAsync` | Drop fields/PresentationView; trim `LauncherGameView` (Next/NextCommand/step Command); merge `GameStatusProjection` into application projection |
| `PlatformStatusPlugin.cs`, `PlatformStatusReadModel.cs` (`Re.LauncherHost`), passive status handler in `PassiveHost` | active/passive status | `GetOverviewAsync`/`GetGameAsync`; status read model only for passive CLI/status | Share compatibility validator; keep passive formatting out of API |
| `GameTargetProductPlugin.cs` | targets list/use/create/delete/checkpoints | `IGamesApi` typed targets | Drop presentation/CLI `--yes`; map errors to `ApiError`; use plan/consent |
| `ContentProductPlugin.cs:197,221`, `ContentDeploymentCommands.cs`, `ContentDeploymentOperations.cs:9`, `ContentArchiveProductPlugin.cs`, `ContentCollectionProductPlugin.cs`, `ContentDownloadProductPlugin.cs`, `ContentPackProductPlugin.cs`, `ContentUpdatePolicyProductPlugin.cs` | content/deployment/archive/collection/download/pack/update commands | `IContentApi` typed queries/plans/applies + operations | Split god `ContentOperationsAdapter` (`ContentProductPlugin.cs:221`, `ContentDeploymentOperations.cs:9`); drop `Next` strings, `--yes`, PresentationView; add plan hash to content install; promote typed download/archive/collection APIs or module ops |
| `DiagnosticsProductPlugin.cs`, `CaptureProductPlugin.cs`, `SaveProductPlugin.cs`, `PlayStatsProductPlugin.cs` | wrappers over workflows | `DiagnosticsWorkflow`, `CaptureWorkflow`, `SaveSnapshotWorkflow`, `IPlayStats` via typed domain APIs | Reuse workflows; strip presentation/fields; unify duplicate `View` records |
| `GameUpdateProductPlugin.cs` | game update/verify/repair | `GameUpdateWorkflow` typed API + operation handles | Replace `ExternalCommand` argv string with typed handoff metadata/module operation ref; replace `--yes`/`--allow-download` with grants |
| `SettingsProductPlugin.cs`, `UpdateProductPlugin.cs`, `ProductUpdateService.cs`, `ProductSettingsService.cs:32` | settings + launcher/desktop updates | `ISettingsApi` + update API | Move `ProductSettingsService` implementation from `Re.LauncherHost` into `Re.Application` in Slice S3; drop presentation; update apply returns operation; keep internal keys hidden |
| `DaemonProductPlugin.cs:39` | daemon lifecycle/attach over CLI | Desktop client / transport lifecycle; `QueryOperations`/`WatchOperation` | Drop `RunCommand`/`Attach --follow`/argv daemon ops from GUI API; keep CLI-only if needed |
| `ServerBrowserProductPlugin.cs` | servers browsing/join | module operation / typed server-browser API over existing `IServerBrowser` contracts | Drop argv/fields; reuse contracts |
| `BackupProductPlugin.cs`, `StorageProductPlugin.cs`, `TrustProductPlugin.cs`, `RecipeFeedProductPlugin.cs`, `LegacyRootImportProductPlugin.cs` | maintenance/authoring/tooling | Leave CLI/tooling or module operations; expose typed only if a GUI workflow needs it | Do not put maintenance/presentation payloads into P0 GUI API |
| `CommandCatalogPlugin.cs`, `CompletionReadModelPlugin`/`CompletionReadModel`, `PassiveHost`, `PassiveLibraryRead` (`Re.LauncherHost`) | CLI catalog/completion/passive fast paths | CLI-only; GUI uses typed API + operation descriptor catalog | Keep separate; delete once passive paths collapse to shared read models/host |
| `modules/Re.Module.Accounts/AccountCommands.cs`, `AccountOperationsAdapter.cs` | account CLI adapter + login prompts | `IAccountsApi` | Extract login/use/refresh/logout into application service returning typed outcomes; keep provider interfaces; move presentation/fields out |
| `modules/Re.Module.Sharing/ShareCommands.cs`, `ShareOperations.cs` | sharing CLI commands | typed Sharing API over `ShareManager`/contracts | Replace `--skip` argv with typed skip ids; preview plan id + grants; reuse `LauncherShare*View` with rename/merge; drop fields |
| `src/Re.Modules/Management/ModuleManagementPlugin.cs:22,707,720,745`, `ModuleManagementOperations.cs:42,2737,2804`, `ModuleInventoryPresentation.cs` | module management + passive presentation | `IModulesApi` typed service + operation handles | Promote public DTOs; merge list/show/audit entries; structure audit findings; split tooling/authoring commands from GUI API; keep passive presenter CLI-only |
| `src/Re.Product/LauncherSurfacePayloads.cs:5-213`, game-specific payloads in `LauncherContract.cs:357-500` | Java/pack/snapshot/version/mod/install views | Module-declared ops/generated contracts; platform saves/snapshots via domain API | Drop game-specific payloads from platform API; merge duplicates with domain contracts (`GameVersionInfo`, `ContentPackage`, `SaveSnapshot`) |

### Flutter pages → API and payload needs

| Flutter file | Current commands/payloads | Target API | Drop / merge / generation |
|---|---|---|---|
| `state/launcher_controller.dart:23` | `overview`, `commands`, `library list`, `asset current`; child lifecycle/event stream; mutable god state | Split `IShellState` (snapshot cache + `StateEvent`/`CatalogChanged` invalidation), `IOperationCoordinator`, `IPromptCoordinator`; query API + operation stream | Drop `lastCommand.hashCode` reload triggers, `startCommand` argv/label model, auto-refresh polling replaced by generation/invalidation events; no fake fallback |
| `ui/home_page.dart:11` | reads `Overview`/games/accounts | `GetOverviewAsync` + state events | Drop hand-written `domain/overview.dart` tolerant decoder; use generated/shared `GameCard`/`AccountSummary` contracts |
| `ui/game_workspace_page.dart:23` | `content list`, `account bindings`, `account use --for`, catalog forms, raw runner | `GetGameAsync`, `QueryContentProfilesAsync`, `QueryAccountBindingsAsync`, `SetAccountBindingAsync`, `Plan/ApplyContent`, `Preview/Launch`, `QueryModuleOperations` generic form | Drop argv raw runner from primary path (keep Tools raw via legacy/op invoke); drop `NextCommand`/`Steps[].Command`; use typed module op catalog |
| `ui/mods_panel.dart:20` | `content list/show/enable/disable/order/sort/search/plan/install`, `content update list/apply`, recipe plan | `IContentApi` + operation handles; recipe pack via module op | Drop plumbed `--game/--instance/--yes` argv; use typed target ids/grants; drop duplicate tolerant payload models |
| `ui/content_deployment_card.dart:18` | `content status/diff/verify/deploy/ingest/purge`; reads `data.error.code` manually | `IContentApi` deployment methods; plan hash + grants; operation handles | Drop `CommandResult` error scraping; use `ApiDiagnostic`; reuse `ContentDeploymentPlan/State` with consent changes |
| `ui/client_update_card.dart:16` | `game update check/versions list/verify/apply`, external command handoff | `GameUpdateWorkflow` typed API; typed handoff/module op | Drop `ExternalCommand` argv parsing/handoff; replace with typed action/operation; no child `rl` |
| `ui/local_library_view.dart` / `library_page.dart:12` | `library list/status/set/play`, catalog forms, tolerant Dart `library.dart` | Typed Library API (unified `LibraryGame` row/detail) + targets/launch | Merge `LocalGameView`, `LocalGameStatus`, `LibraryEntryView` into one summary/detail contract; drop `Command` argv field and duplicate decoders; passive read model snapshots remain CLI/internal |
| `ui/accounts_page.dart:12` | `account list/bindings/login/logout/use`; local `_seenCommand` post-frame refresh | `IAccountsApi` + `OperationPrompt`/`OperationFinished` + `DomainChanged` | Drop flat fields/argv; merge `LauncherAccountList`/`LauncherAccountView` into `AccountsState`/`AccountSummary`; bindings via typed API; prompts via events |
| `ui/modules_page.dart:18` | `module list/audit`, catalog form for install/remove/update/rollback, reload catalog/overview | `IModulesApi` queries/plans/operations + `CatalogChanged` | Drop raw payload maps/audit string errors; merge list/show/audit rows; refresh on catalog generation |
| `ui/registry_page.dart:12` | `module registry list/install` | `QueryRegistryAsync` + plan/install operation | Drop CLI `--registry` argv; registry source typed; show permissions/trust in plan |
| `ui/settings_page.dart:14` | `settings list/set`, `asset current/list/apply`, `update check/apply/desktop` | `ISettingsApi` + update API; appearance service app-local | Drop `CommandResult`/fields; typed `SettingView` control kinds; appearance assets are desktop-owned |
| `ui/sharing_page.dart:59` | `share list/targets/sync/code/preview/import/create/update/policy/rollback/publish/refresh/remove` | Typed Sharing API (share manager) + operations + preview plan/grants | Reuse `LauncherShare*View` renamed/public; drop `--skip`/`--yes`/argv; merge duplicate `profile.reference`/id views; paginate lists/revisions |
| `ui/stats_page.dart:16` | `stats summary/export` | `IPlayStats` typed API | Drop tolerant payload map; typed `PlayStatsSummary`; export output path via app dialog/typed request |
| `ui/tools_page.dart:13` | `doctor`, `daemon status`, `ops list`, `attach --follow`, raw command runner/catalog form | `GetDoctorReportAsync`, operation queries/watch/cancel/prompt; module operation invoke/form | Drop `RunCommand`/`Attach` paths from normal UI (keep explicit legacy/debug escape hatch); reuse `DoctorReport`; drop field-map parsing |
| `ui/party_page.dart:174` | `party status/host/join/leave/approve/deny/kick`; `NetplaySessionsView` | Typed netplay API or module-declared operations with descriptors | Drop flat-field `Code`/`Address` scraping (`fieldMap`); promote typed netplay session view/actions; decide typed platform vs module ops |
| `ui/activity_page.dart:10` | `controller.operations`, `lastCommand` panels | `QueryOperationsAsync` + `WatchOperationAsync` + prompt/consent events | Drop `CommandResultCard` field/label rendering for domain results; render typed diagnostics/result schema; sequence-gap resync |
| `ui/command_form.dart` / `command_panel.dart` | argv builder from `LauncherCommandCatalog`; flag/effect/consent/preflight heuristics | Generic schema-driven module operation form + typed platform plans | Platform screens stop using it; generated form applies only to module operations via schema IR; drop argv/preflight argv mapping |
| `backend/fake_launcher_gateway.dart:13`, `domain/payloads.g.dart`, `payload-schemas.json`, `tools/Re.PayloadGen/Program.cs:33,425` | fake backend + reflection payload codegen from official sibling assemblies | `Rook.Desktop.Core` test fakes explicit; schema IR generator (`Re.ContractGen`) for generated contracts | Delete fake from packaged path; delete custom payload-schema format and reflection scanner once schema IR/descriptors replace it |

### Hand-written vs generated

- **Hand-written canonical C#**: platform P0 API contracts and query/command/event/error/consent/plan records (shared by in-process host, daemon client, CLI presenters, desktop). They live once in `Re.Product`; no duplicate `Launcher*View`/domain records.
- **Generated from schema IR/descriptors**: module operation descriptors, module schemas/JSON Schema/validators, generated C# module/official-operation DTOs and clients, WIT/guest contracts if sandbox needs them, and (during transition only) any Dart models still required by the Flutter shell. Source generator replaces runtime `[Command]` reflection and `Re.PayloadGen`; one canonical JSON emitter shared with signature/descriptor generation (`ModuleDescriptor.WriteCanonical`/`ModuleSignaturePayload` direction, avoiding drift noted in roadmap gap 6). Never generate from the current incomplete `payload-schemas.json`.

---

## 5. Project/assembly boundaries, ownership, daemon model

### Minimal boundaries

- **`Re.Product`** — owns public P0 API contracts (`Re.Product.Api`), shared domain DTOs/errors/events/plans, and existing library/settings/local-identity/sharing contracts; remove `ProductPresentation`, `FetchPresentation`, `Launcher*View` CLI payloads from its public surface (move presentation helpers to CLI). No dependency on CLI/Host/Kernel.
- **`Re.Module.Contracts`** (public Apache-2.0 SDK surface) — module-facing capability seams (`IGameStatus`, `IContentGame`, `IContentApply`, `IGameUpdate`, `ISaveGame`, `IAccountProvider`, `IShareGame`, etc.), operation descriptor/schema IR contract types, and module APIs. Remove `IProductOperations`/`ProductCommandResult`/`ProductCommand`/UI/presentation helpers and `Re.Cli.UiKit` references from SDK packaging.
- **`Re.Application`** — owns `Re.Application.Api` implementations and domain workflows: overview/game projection, content/deployment plans+applies, accounts orchestration, module operations wrapper, settings/updates, operation session/event/ledger hosting, launch/reconciliation gates, doctor/capture/save/play services. No argv/presentation types. `IApplicationApi` implementation is transport-neutral.
- **`Re.LauncherHost`** (new; created in Slice S1 from `Re.Cli.App/Program.cs` and `ReCliApplication`) — single composition root: global bootstrap/option scan, passive router/read models, active module/plugin generation, service graph, module operation registry, application API instance, command surface, generation reload drain, worker host entry. `rl` and daemon both consume it; no duplicate composition or surface build.
- **`Re.Modules`** — module catalog/descriptors/read models/trust/management operations; owns typed module management service (split from `ProductCommandResult` adapter) and descriptor-based operation discovery. References `Re.Application`/`Re.Product`/`Re.LauncherHost` hosting seams.
- **`Re.Cli` + `Re.Cli.App` (`rl`)** — thin argv adapter, completions, passive CLI/read-model presentations, machine/rich presenters, CLI-only tooling; resolves `IApplicationApi` from `Re.LauncherHost` in-process for one-shot commands. No product behavior beyond presentation. `RunCommand`/`StartCommand`/`DaemonProductPlugin` remain only for legacy raw tools until removed.
- **`Re.Daemon` + `Re.Daemon.Client`** — daemon server hosts `Re.LauncherHost` generation and serves `IApplicationApi` over local IPC (versioned JSON-lines over Unix socket/Windows token loopback, or a small binary/JSON protocol; no double JSON). `Re.Daemon.Client` is a thin net10 project referencing only contracts (`Re.Product`) implementing the same `IApplicationApi` proxy and state/operation subscriptions; used by Avalonia and optionally CLI attach. If a language-neutral wire is not required, retire Rust `rookd`/gRPC/proto and its redundant JSON re-encoding; if retained, keep it a dumb proxy with no ledger/product logic.
- **Desktop** — `Rook.Desktop.Core` (net10, no Avalonia): viewmodels/services, query cache, event subscription/resync, operation coordinator, prompt/consent/preflight coordinator, error presenter, pagination; talks only to `IApplicationApi` (in-process test host or daemon client). `Rook.Desktop.App` (Avalonia 12): views/theme/native pickers/clipboard/packaging; compiled bindings/CommunityToolkit.Mvvm; tests VM + headless + real daemon integration. No Flutter/`prism_ui`/HyPrism code.
- Existing engines (`Re.Kernel`, `Re.Host`, `Re.Platform.Local`, `Re.GameKit`, `Re.Accounts`, `Re.Sharing`, `Re.Sandbox.Worker`) remain domain/engine owners; no GUI dependencies.

### In-process vs IPC

- `Re.LauncherHost` constructs one `ApplicationRuntime` containing `IApplicationApi` over the loaded module generation, one `OperationSessionHost` + `OperationEventHub` + durable ledger, and one module operation registry bound to the catalog generation.
- CLI one-shot uses the host's API in-process (no persistent ledger across processes unless it starts/submits to daemon). Daemon keeps the host runtime alive, owns the single operation ledger/recovery/reload/scheduled work, and exposes the same interface via `Re.Daemon` server. Desktop uses `Re.Daemon.Client` proxy; tests can inject the in-process host implementation.
- Long-running operations run in the daemon generation in-process for non-isolated trusted modules (no child `rl` process); isolated/sandboxed modules dispatch through the existing worker/broker seam. Module prompts/progress use the host prompt/progress interfaces (`IPrompt`/`IProgress`) bridged to `OperationPromptEvent`/`OperationProgressEvent` and `AnswerPrompt`/cancel; no stderr parsing or `--json` child composition.
- Invariants/risks:
  - One ledger/one truth: only the host runtime hosting the operation owns the id and ledger; no GUI-side operation registry/ledger; clients reconnect by operation id + sequence; terminal state is durable, history bounded; gaps trigger resync.
  - Generation binding: snapshots/cursors/plans bind catalog generation + digest + trust mode + scope; reject stale/mismatched snapshots/cursors; reload drains operations and swaps generation atomically; old-generation operations refuse new mutations.
  - Consent/effects/plan hashes enforced host-side with the same planner; revalidate under lock; never trust UI flags; no secret in events/payloads/logs/history.
  - Module isolation boundary: descriptors/IR only across seam; no CLR types/handles/reflection for guest/isolated modules; host validates input/output schemas and effects.
  - Error mapping: preserve stable codes from existing exceptions; avoid `command.failed`; diagnostics carry structured details; no locale-dependent parsing.
  - Transport: one serialization pass, typed `JsonElement`/generated DTOs, no stringified envelopes; token/endpoint rules parity; cancellation does not kill process on disconnect; explicit cancel only.
  - Compatibility: API major handshake, per-operation schema digest; generated contracts versioned; passive read-model compatibility shared with static projection; no silent fake backend in packaged builds.
  - Performance: daemon first cached page/passive targets; avoid reflection per invocation; coalesce state events; avoid re-reading module assemblies for GUI queries; keep read-model scale work (module audit/help budgets) out of GUI hot path.

### Suggested first vertical slice

**Slice 0 (end-to-end seams):** extract `Re.LauncherHost` composition + implement `IApplicationApi` v0 with `GetOverviewAsync`, `QueryOperationsAsync`, `WatchOperationAsync`, `AnswerPromptAsync`, `CancelOperationAsync`, `WatchStateAsync`; serve it through the existing daemon endpoint with a versioned typed protocol and `Re.Daemon.Client` proxy; build a minimal `Rook.Desktop.Core` + Avalonia shell/Home/Activity showing the overview, live operation progress/log, and a prompt/cancel path; include one descriptor/schema-driven fixture module operation with preflight + consent (`QueryModuleOperations`/`InvokeReadOnly`/`StartModuleOperation`) to prove generic forms, effect consent, plan hash, prompt and cancellation through host → daemon → IPC → Avalonia. This validates the API, host extraction, single ledger, event replay, descriptor/schema generation and client proxy before porting content/accounts/modules screens. Next slice: content profiles/plan/apply/deploy with plan hash + consent, then accounts/bindings and modules/registry.

---

## Toolkit-neutral visual model (decision 2026-12-17)

The GUI toolkit is not yet fixed (Avalonia is the current candidate, not a commitment). Module visuals therefore belong to a toolkit-neutral presentation layer, and each GUI adapter decides how to render them.

- **Core visual contract is toolkit-neutral:** add a versioned presentation model (for example `ViewDocument` / semantic widgets such as section, cards, table, form, tabs, progress, log, text, media, web view, frame surface, actions) in a toolkit-neutral assembly (e.g. `Re.Product.Visual`/`Re.Module.Contracts`), flowing through the same canonical descriptor/schema pipeline (Stage 3): view version, routes/actions/queries, capabilities, content-addressed assets, fallback. No Avalonia/XAML/Spectre/Flutter types in module contracts, `Re.Product`, `Re.Application`, or descriptors.
- **GUI layer is a renderer adapter:** `Rook.Desktop.Core` owns toolkit-neutral viewmodels/state/operation/prompt/consent coordination; a GUI-specific project (Avalonia now, another toolkit later) owns the widget registry, theme, native dialogs, and rendering. The same view model can have a text/JSON/CLI renderer and a headless conformance/test renderer. Host capabilities are semantic (`WebView`, `FrameSurface` with RGBA frames/input/audio, media playback, file picker, notifications, terminal); the GUI maps each capability to its native control/API.
- **Module visuals are tiered:** (0) schema-generated forms/lists/details from operation/query schemas; (1) declarative `ViewDocument` rendered by the host widget whitelist with capability negotiation and fallback; (2) host-owned capability surfaces for rich content (e.g. web/player for a YouTube-like module, frame+input+audio for a Doom-like module, run from sandboxed worker/broker); (3) only if genuinely needed, trusted first-party renderer/control extensions.
- **First-party extensions never contaminate core contracts:** first-party modules may extend a specific GUI toolkit (e.g. register a custom renderer/control in an Avalonia host-extension SPI), but that lives in the GUI adapter/host extension ABI, is trusted/versioned separately, and has a declarative/capability fallback so the module still works in CLI/headless/another GUI. Sandboxed/third-party modules never load UI assemblies into the GUI process.
- **Conformance gate:** a neutral renderer conformance suite (view document validation, widget mapping/fallback, capability negotiation, golden/headless snapshots, security tests for assets/CSP/frame/input limits) must pass per GUI adapter; only then is a toolkit's module UI considered supported.
- **Candidate neutral library (`Respect.Views` style):** this presentation model is generic enough to live outside Rook, like Respect.CommandLine, if kept strictly free of Rook vocabulary (no modules/games/consent/ledger/daemon/trust). Proposed split: `Respect.Views` core model + validation + source-gen JSON + capability/fallback semantics; optional renderer host/conformance packages; toolkit adapters such as `Respect.Views.Avalonia` / text/headless kept separately. Rook owns only mapping its operations/plans/descriptors/capabilities to those contracts and implementing renderers. Do not fold it into `Respect.CommandLine` core or start a full framework before the Rook module-operation vertical slice validates the minimal model; prototype/extract after S5 is proven, not in a vacuum.

## Open decisions

1. **Contract assembly split**: keep P0 contracts in `Re.Product` (minimal assemblies) vs create `Re.Application.Contracts`; and final license/packaging of `Re.Product`.
2. **`IApplicationApi` method shape**: domain-specific typed interfaces (recommended) vs a single generic query/invoke envelope; whether exceptions (`ApiException`) or `Result<T>` is the primary refusal mechanism.
3. **Module operation identity/versioning**: operation id scheme (`owner/name@major` vs existing command id), relationship to CLI command ids/routes, and how dynamic/in-process-only commands map to the GUI catalog.
4. **Schema IR coverage**: adding tagged results, file/opaque refs, dictionaries/maps and effect/consent metadata to `Re.ContractGen` IR; whether `EffectPlanView` is a required preflight output schema for all effectful module ops.
5. **Pagination**: cursor-only everywhere vs provider page/limit for content search and library; whether list responses expose totals.
6. **Transport retirement**: direct C# daemon client + retire Rust `rookd`/gRPC/proto (recommended first) vs keep a language-neutral wire; exact Windows endpoint/token compatibility.
7. **Prompt/consent UX contract**: exact `PromptKind` set and validation rules; whether `Show` is a prompt event or log/info; how module `IPrompt` maps to operation prompts and whether module SDK changes in Phase 3 or Stage 3 cut.
8. **Error vs domain result boundary**: which existing workflow exceptions become `ApiError` vs normal result fields (e.g., verify drift, plan `CanApply=false`), and how much display text/DTO localization remains in contracts.
9. **Scope of GUI domains**: whether authoring/maintenance surfaces (`module new/pack/check/schema`, storage/trust/backup tools, party/netplay) are typed API domains or module-declared operations/CLI-only in the first Avalonia waves.
10. **Raw tools/compat**: how long `RunCommand`/`StartCommand` remain for the Tools escape hatch and what guard prevents platform screens from reusing argv.