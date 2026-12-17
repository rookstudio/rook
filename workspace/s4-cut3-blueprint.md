# S4 Cut 3 (S4.3) Implementation Blueprint — Typed Daemon Protocol, Server, Client, CLI Cutover, Legacy Wire Deletion

Read-only design output from current repo inspection. No files were modified; no `dotnet`, build, test, or git commands were run.

---

## 0. Decisions that drive the rest of the blueprint

1. **Three new projects, one dependency direction:** `Re.Daemon.Protocol` (references only `Re.Product` + BCL), `Re.Daemon` (references Protocol + `Re.LauncherHost` + `Re.Application` + `Re.Product` + `Re.Kernel`), `Re.Daemon.Client` (references Protocol + `Re.Product` only). `Re.LauncherHost` gets `InternalsVisibleTo` for `Re.Daemon`/`Re.Daemon.Tests` but **no project reference** to any daemon project; `Re.Cli.App` composes the daemon entry callback and the typed client.
2. **One connection, multiplexed, framed binary header + source-generated UTF-8 JSON body.** Not derived from `DaemonProtocol` JSON-lines. No `JsonElement`/`payloadJson`/`dataJson` on wire DTOs.
3. **Server routes process-scoped operations/state to `ApplicationCore` directly and generation-owned calls to `GenerationManager.Current.Api`.** Operations API (`QueryOperations`, `GetOperation`, `WatchOperation`, `CancelOperation`, `AnswerPrompt`, outcome read) and `WatchState` use the process core/state directly so they work across reload/drain and for old generations; queries/plans/single-step mutations/operation starts use the current generation (with a generation lease).
4. **Wire results are a closed typed union (`OperationResultValue`)**, one derived record per registered `OperationResultContract` (17 current contracts). The coordinator keeps canonical bytes in the ledger; the server decodes once through `ApplicationApiJsonContext` and writes the typed value inline; the client decodes to `T` via a closed switch + `OperationResultContracts`. No JSON string payload on the wire.
5. **`ApiException` is `sealed`** (`src/Re.Product/Api/ApplicationApiContracts.cs:170`). Do **not** introduce `DaemonClientException : ApiException`; use `ApiException` with `ApiError.Code` from `DaemonErrorCodes`. Unsealing would change the approved `PublicApi.Re.Product.txt` surface.
6. **Endpoint collision must be resolved explicitly.** `DaemonEndpointPaths` and existing `ProductPaths.DaemonSocket` both name `daemon.sock`/`daemon.endpoint`; there is no distinct "old endpoint". A frozen legacy listener therefore cannot share the typed endpoint without protocol sniffing (rejected). **Recommendation: land Cut 3 + Cut 4 (Rust `daemon/`, proto, Flutter desktop) as one release train and delete old wire outright.** If Flutter must remain in `main`, the only clean alternative is a separately named legacy ingress (`daemon.legacy.sock`/`daemon.legacy.endpoint`) bound only for `rookd`, with `ROOK_RL_DAEMON_SOCKET` pointed at it by the desktop launcher; see §4.5 for guard and cost.
7. **Cut 2 host fixes required before wiring the server** (detailed in §5.3): cross-generation leases for every API call, kernel recovery once under the startup lock before generation load, bounded shutdown, non-generic outcome accessor, `daemon.busy` code ownership, core limit alignment, trust-rollback/reload fixes from `workspace/s4-cut2-review.md`.

---

## 1. Assemblies, files, and API-facing types

### 1.1 Projects and dependency graph

| Project (new/changed) | Project references | Owns | Key settings |
|---|---|---|---|
| `src/Re.Product` (changed) | `Re.Module.Contracts`, `Re.Abi`, `Re.Contracts.Commands`, `Re.Vocab.Core` | Shared API contracts, `DaemonEndpointPaths`, result contract registry, JSON context; add any new codes (`ApiErrorCodes.DaemonBusy`, `ApiErrorCodes.ModuleContractMismatch`) | Existing `InternalsVisibleTo` list; **no** new project refs |
| `src/Re.Application` (changed) | existing | `ApplicationCore`, `OperationCoordinator`, `StateHub`, `EffectPlanner`, store, API implementations; non-generic outcome read; kernel-recovery hook wiring | add `InternalsVisibleTo Include="Re.Daemon"` (for internal `ApiErrorMapper` or expose it); keep no daemon refs |
| `src/Re.LauncherHost` (changed) | existing; **no** `Re.Daemon`, **no** `Re.Daemon.Client` | `LauncherRuntime`, `GenerationManager`, `HostGeneration`, `DaemonOperationScheduler`, generation factory; `LauncherHostOptions.RunDaemon` callback | add `InternalsVisibleTo` for `Re.Daemon`, `Re.Daemon.Tests`; remove old `DaemonGateway`/`DaemonComposition`/`LegacyDaemonWireHost` |
| `src/Re.Platform.Local` (changed) | existing | `ProductPaths` exposes `DaemonEndpointPathInfo` derived from `DaemonEndpointPaths`; fixes path drift (see §2.2) | no daemon ref |
| `src/Re.Daemon.Protocol` (new) | `..\Re.Product\Re.Product.csproj` | Frame header/codec, call/reply/event/stream/control/hello DTO unions, result-value union, capabilities, error codes, limits, source-gen `DaemonProtocolJsonContext`, endpoint/pid/lock file primitives | `<IsAotCompatible>true</IsAotCompatible>`, `InternalsVisibleTo` `Re.Daemon`, `Re.Daemon.Client`, `Re.Daemon.Tests`; no host/application/client refs |
| `src/Re.Daemon` (new) | `Re.Daemon.Protocol`, `Re.LauncherHost`, `Re.Application`, `Re.Product`, `Re.Kernel` | `DaemonProcess`, listener (Unix socket + Windows loopback), auth/handshake, connection/session writer, call dispatcher, stream pumps, control handlers, startup lock/recovery/endpoint publication, legacy row migration | `<IsAotCompatible>` not required (host-referencing); `InternalsVisibleTo Re.Daemon.Tests`; no `Re.Cli`/`Re.Cli.App` reference (though `Re.LauncherHost` transitively references `Re.Cli` until S7 — do not use it) |
| `src/Re.Daemon.Client` (new) | `Re.Daemon.Protocol`, `Re.Product` | `DaemonClient : IApplicationApi, IDaemonControl`, connection manager, reconnect/replay/resync, `OperationHandle<T>` proxy, `DaemonProcessLauncher`/`IDaemonProcessLauncher`, `DaemonClientOptions`, `DaemonClientStatus`, `DaemonLifecycle` | `<IsAotCompatible>true</IsAotCompatible>`, `InternalsVisibleTo Re.Daemon.Tests` |
| `src/Re.Cli.App` (`rl`, changed) | add `Re.Daemon`, `Re.Daemon.Client`, `Re.Daemon.Protocol` | `Program.cs` wires `LauncherHostOptions.RunDaemon`; `PlatformComposition` builds typed client/control and presenter; `ProductUpdateService` uses `IDaemonControl` | existing single-file R2R publish |
| `src/Re.Cli` (changed) | existing; no daemon ref needed if presenter stays in `Re.Cli.App` | `Commands/Product/DaemonCommands.cs`: remove `daemon.probe`, update descriptions; keep command IDs/inputs and payload views | `Re.Product` payload views kept |
| `tests/Re.Daemon.Tests` (new) | `Re.Daemon`, `Re.Daemon.Client`, `Re.Daemon.Protocol`, `Re.LauncherHost`, `Re.Product`, `Re.Application`, `Re.Kernel` | protocol/server/client/endpoint/recovery/control tests over real sockets and in-process fixtures | add to `rook.slnx` + gate test list + regenerate test baseline via `scripts/update-test-baseline.sh` |

`Re.LauncherHost` currently references `Re.Cli` (`Re.LauncherHost.csproj`) because `ReCliPlugin`/`LauncherApplicationOptions` live there; leave that until S7. `Re.Daemon` must not add `using Re.Cli`/`using Spectre`; the no-CLI guard test must scan compiled references/strings and source.

### 1.2 `Re.Daemon.Protocol` file/type layout

```
src/Re.Daemon.Protocol/
  Re.Daemon.Protocol.csproj
  DaemonWire.cs                 // Magic="RKD1", WireVersion=1, FrameKind enum, flags
  DaemonFrameHeader.cs          // readonly record struct/struct; 16-byte encode/decode LE
  DaemonLimits.cs               // all numeric limits (§2.1)
  DaemonFrameCodec.cs           // ReadFrameAsync/WriteFrameAsync, per-kind max, polymorphic dispatch,
                                //   JsonTypeInfo lookup from DaemonProtocolJsonContext; no reflection
  DaemonProtocolJsonContext.cs  // [JsonSourceGenerationOptions(camelCase, ignore null)]
  DaemonHandshake.cs            // HelloRequest, HelloResponse, [Flags] DaemonCapabilities
  DaemonCalls.cs                // abstract DaemonCall [JsonPolymorphic("type")] + derived calls
  DaemonReplies.cs              // abstract DaemonReply [JsonPolymorphic("type")] + derived replies
  OperationResultValue.cs       // abstract OperationResultValue [JsonPolymorphic("type")] + 17 derived
  DaemonEvents.cs               // abstract DaemonStreamEvent [JsonPolymorphic("type")] +
                                //   OperationStreamEvent, StateStreamEvent
  DaemonStreamControl.cs        // abstract DaemonStreamControl: StreamEnd, StreamError(ApiError),
                                //   StreamCancel
  DaemonControl.cs              // StatusCall/Reply, StopCall/Reply, DrainCall/Reply, CancelDrainCall,
                                //   ReloadCall/Reply, ControlOkReply, PingCall/PongReply, DaemonStatusSnapshot
  DaemonErrorCodes.cs           // daemon.* transport codes
  DaemonEndpointRecord.cs       // record(int Port, string Token, int WireVersion)
  DaemonEndpointStore.cs        // atomic endpoint/token write/read/delete-if-owned; private permissions
  DaemonPidFile.cs              // DaemonPidRecord(pid,startMs,uid), write/read/match/signal helpers
  DaemonLockFile.cs             // exclusive startup lease (FileShare.None)
```

All public records use positional immutable records (`wire-first` convention). `DaemonEndpointStore`/`DaemonPidFile`/`DaemonLockFile` are in Protocol because server and client must use **one** identity/permission implementation; they contain no Application/Host types.

### 1.3 Complete request/reply union for every `IApplicationApi` method

All calls derive `DaemonCall` with `"type"` discriminator. Replies derive `DaemonReply`. Every stream-opening call replies `StreamOpenedReply(uint StreamId)`; events carry the stream id in the frame `correlationId`.

#### Queries, plans and single-step calls (unary `Reply`, errors via `Error` frame)

| `IApplicationApi` method | Call (discriminator) + fields | Reply + payload |
|---|---|---|
| `GetOverviewAsync` | `GetOverviewCall(OverviewQuery? Query)` | `OverviewReply(OverviewSnapshot Value)` |
| `GetGameAsync` | `GetGameCall(string GameId)` | `GameReply(GameCard Value)` |
| `GetDoctorReportAsync` | `GetDoctorReportCall()` | `DoctorReportReply(DoctorReport Value)` |
| `QueryTargetsAsync` | `QueryTargetsCall(TargetsQuery Query)` | `TargetsPageReply(Page<GameTarget> Page)` |
| `GetTargetAsync` | `GetTargetCall(string GameId, string TargetId)` | `TargetReply(GameTarget Value)` |
| `PlanTargetSwitchAsync` | `PlanTargetSwitchCall(string GameId, string TargetId)` | `EffectPlanReply(EffectPlanView Plan)` |
| `QueryCheckpointsAsync` | `QueryCheckpointsCall(CheckpointQuery Query)` | `CheckpointsPageReply(Page<GameTargetCheckpoint> Page)` |
| `PreviewLaunchAsync` | `PreviewLaunchCall(LaunchCommand Command)` | `LaunchPlanReply(LaunchPlanView Plan)` |
| `QueryContentProfilesAsync` | `QueryContentProfilesCall(ContentProfilesQuery Query)` | `ContentProfilesPageReply(Page<ContentProfile> Page)` |
| `GetContentProfileAsync` | `GetContentProfileCall(string GameId, string InstanceId)` | `ContentProfileReply(ContentProfile Value)` |
| `SearchContentAsync` | `SearchContentCall(ContentSearchQuery Query)` | `ContentSearchPageReply(Page<ContentPackage> Page)` |
| `PlanContentAsync` | `PlanContentCall(ContentPlanCommand Command)` | `ContentPlanReply(ContentPlanView Plan)` |
| `SetContentEnabledAsync` | `SetContentEnabledCall(ContentToggleCommand Command)` | `ContentProfileReply(ContentProfile Value)` |
| `ReorderContentAsync` | `ReorderContentCall(ContentOrderCommand Command)` | `ContentProfileReply(ContentProfile Value)` |
| `SortContentAsync` | `SortContentCall(ContentSortCommand Command)` | `ContentProfileReply(ContentProfile Value)` |
| `GetDeploymentStateAsync` | `GetDeploymentStateCall(DeploymentQuery Query)` | `DeploymentStateReply(ContentDeploymentState Value)` |
| `PlanDeploymentAsync` | `PlanDeploymentCall(DeploymentQuery Query)` | `DeploymentPlanReply(ContentDeploymentPlanView Plan)` |
| `VerifyDeploymentAsync` | `VerifyDeploymentCall(DeploymentQuery Query)` | `DeploymentVerificationReply(LauncherContentDeploymentVerification Value)` |
| `PlanDeploymentPurgeAsync` | `PlanDeploymentPurgeCall(DeploymentPurgePlanQuery Query)` | `EffectPlanReply(EffectPlanView Plan)` |
| `QueryPackGenerationsAsync` | `QueryPackGenerationsCall(PackQuery Query)` | `PackGenerationsPageReply(Page<ContentPackGeneration> Page)` |
| `CheckPackAsync` | `CheckPackCall(PackCheckQuery Query)` | `PackCheckReply(ContentPackCheck Value)` |
| `PlanPackApplyAsync` | `PlanPackApplyCall(PackApplyPlanQuery Query)` | `EffectPlanReply(EffectPlanView Plan)` |
| `PlanPackRollbackAsync` | `PlanPackRollbackCall(PackRollbackPlanQuery Query)` | `EffectPlanReply(EffectPlanView Plan)` |
| `QueryContentUpdatesAsync` | `QueryContentUpdatesCall(ContentUpdatesQuery Query)` | `ContentUpdatesPageReply(Page<ContentUpdateStatus> Page)` |
| `PlanContentUpdateCheckAsync` | `PlanContentUpdateCheckCall(ContentUpdateCheckQuery Query)` | `EffectPlanReply(EffectPlanView Plan)` |
| `SetContentUpdatePolicyAsync` | `SetContentUpdatePolicyCall(ContentUpdatePolicyCommand Command)` | `ContentUpdatePolicyReply(ContentUpdatePolicy Value)` |
| `PlanContentUpdateAsync` | `PlanContentUpdateCall(ContentUpdatePlanQuery Query)` | `EffectPlanReply(EffectPlanView Plan)` |
| `QueryAccountsAsync` | `QueryAccountsCall(AccountsQuery? Query)` | `AccountsReply(AccountsState Value)` |
| `QueryAccountBindingsAsync` | `QueryAccountBindingsCall(string? ConsumerId, PageRequest? Page)` | `AccountBindingsPageReply(Page<AccountBinding> Page)` |
| `SetAccountBindingAsync` | `SetAccountBindingCall(string ConsumerId, string AccountId)` | `AccountBindingReply(AccountBinding Value)` |
| `QueryOperationsAsync` | `QueryOperationsCall(OperationsQuery Query)` | `OperationsPageReply(Page<OperationSummary> Page)` |
| `GetOperationAsync` | `GetOperationCall(string OperationId)` | `OperationSummaryReply(OperationSummary? Value)` (found flag in nullable field; no exception for unknown) |
| `CancelOperationAsync` | `CancelOperationCall(string OperationId)` | `CancelReply(CancelResult Result)` |
| `AnswerPromptAsync` | `AnswerPromptCall(string OperationId, PromptAnswer Answer)` | `PromptAnswerReply(PromptAnswerResult Result)` |
| `GetSettingsAsync` | `GetSettingsCall()` | `SettingsReply(SettingsSnapshot Value)` |
| `GetSettingAsync` | `GetSettingCall(string Key)` | `SettingReply(SettingView Value)` |
| `SetSettingAsync` | `SetSettingCall(string Key, string Value)` | `SettingReply(SettingView Value)` (trust-mode reload failure is `ErrorFrame` with `catalog.reload-failed`) |
| `GetLocalIdentityAsync` | `GetLocalIdentityCall()` | `LocalIdentityReply(LocalIdentity? Value)` |
| `RenameLocalIdentityAsync` | `RenameLocalIdentityCall(string DisplayName)` | `LocalIdentityReply(LocalIdentity Value)` |

#### Operation starts (18 methods; each carries a required client-supplied `IdempotencyKey`)

The proxy generates one key per logical call (`"act_" + Guid.NewGuid().ToString("N")`; server `OperationIds.ResolveIdempotencyKey` accepts any non-empty trimmed key) and **reuses the same key on retries of that call**. Reply for all: `OperationStartedReply(string OperationId, bool AlreadyRunning, OperationSummary Summary)`. Same key + same fingerprint + same result contract returns existing operation with `AlreadyRunning=true`; same key + different fingerprint/type returns `operation.id-conflict`.

| Method | Call record (discriminator) | Result contract |
|---|---|---|
| `SelectTargetAsync` | `SelectTargetCall(TargetSelectCommand Command, string IdempotencyKey)` | `re.application.result.game-target` |
| `CreateTargetAsync` | `CreateTargetCall(GameTargetCreateCommand Command, string IdempotencyKey)` | `game-target` |
| `DeleteTargetAsync` | `DeleteTargetCall(GameTargetDeleteCommand Command, string IdempotencyKey)` | `game-target` |
| `CreateCheckpointAsync` | `CreateCheckpointCall(CheckpointCreateCommand Command, string IdempotencyKey)` | `game-target-checkpoint` |
| `RestoreCheckpointAsync` | `RestoreCheckpointCall(CheckpointRestoreCommand Command, string IdempotencyKey)` | `game-target-checkpoint-restore` |
| `LaunchAsync` | `LaunchCall(LaunchCommand Command, ConsentGrant Consent, string IdempotencyKey)` | `launch-outcome` |
| `ApplyContentAsync` | `ApplyContentCall(ContentApplyCommand Command, string IdempotencyKey)` | `content-apply-outcome` |
| `ApplyDeploymentAsync` | `ApplyDeploymentCall(DeploymentApplyCommand Command, string IdempotencyKey)` | `content-deployment-result` |
| `IngestDeploymentAsync` | `IngestDeploymentCall(DeploymentIngestCommand Command, string IdempotencyKey)` | `content-deployment-ingest-result` |
| `PurgeDeploymentAsync` | `PurgeDeploymentCall(DeploymentPurgeCommand Command, string IdempotencyKey)` | `content-deployment-result` |
| `ApplyPackAsync` | `ApplyPackCall(PackApplyCommand Command, string IdempotencyKey)` | `content-pack-result` |
| `PinPackAsync` | `PinPackCall(PackPinCommand Command, string IdempotencyKey)` | `content-pack-result` |
| `RollbackPackAsync` | `RollbackPackCall(PackRollbackCommand Command, string IdempotencyKey)` | `content-pack-result` |
| `CheckContentUpdateAsync` | `CheckContentUpdateCall(ContentUpdateCheckCommand Command, string IdempotencyKey)` | `content-update-check-outcome` |
| `ApplyContentUpdateAsync` | `ApplyContentUpdateCall(ContentUpdateApplyCommand Command, string IdempotencyKey)` | `content-update-result` |
| `StartLoginAsync` | `StartLoginCall(AccountLoginCommand Command, string IdempotencyKey)` | `account-login-outcome` |
| `RefreshAccountAsync` | `RefreshAccountCall(string AccountId, string IdempotencyKey)` | `account-refresh-outcome` |
| `RemoveAccountAsync` | `RemoveAccountCall(string AccountId, ConsentGrant Consent, string IdempotencyKey)` | `account-remove-outcome` |

#### Outcome read (non-generic wire call)

| Method | Call | Reply |
|---|---|---|
| `GetOperationOutcomeAsync<T>` | `GetOperationOutcomeCall(string OperationId, OperationResultContract ExpectedContract)` | `OperationOutcomeReply(bool Found, string? OperationId, OperationStatus Status, OperationResultContract? Contract, OperationResultValue? Value, ApiError? Error, IReadOnlyList<ApiDiagnostic> Diagnostics)` |

`OperationResultValue` derived records (discriminator = contract id suffix): `GameTargetValue(GameTarget Value)`, `GameTargetCheckpointValue`, `GameTargetCheckpointRestoreValue`, `LaunchOutcomeValue`, `ContentApplyOutcomeValue`, `ContentDeploymentResultValue`, `ContentDeploymentIngestResultValue`, `ContentPackResultValue`, `ContentUpdateResultValue`, `ContentUpdateCheckOutcomeValue`, `AccountLoginOutcomeValue`, `AccountRefreshOutcomeValue`, `AccountRemoveOutcomeValue`, `Int32Value(int Value)`, `Int64Value(long Value)`, `BooleanValue(bool Value)`, `StringValue(string Value)`. Server maps by `OperationResultContracts.TryResolveType` + `ApplicationApiJsonContext.Default.GetTypeInfo(type)`; unknown contract → reply with `Value=null`, `Contract` as stored; client decode mismatch yields `operation.result-unsupported` (matching in-process `DecodeOutcome`).

#### Streams

| Method | Call | Stream |
|---|---|---|
| `WatchOperationAsync(operationId, afterSequence)` | `WatchOperationCall(string OperationId, long AfterSequence)` | `StreamOpenedReply(StreamId)`; `Event` frames `OperationStreamEvent(OperationEvent Event)` replaying `sequence > AfterSequence` then live; ends with `StreamControl(StreamEnd)` or `StreamControl(StreamError(ApiError))` (`operation.resync-required` with details `earliestSequence`/`lastSequence`, `operation.not-found`). Disconnect/`StreamCancel` stops tailing only; never cancels the operation. |
| `WatchStateAsync(cursor, filter)` | `WatchStateCall(StateCursor Cursor, StateQuery? Filter)` | `StreamOpenedReply(StreamId)`; `Event` frames `StateStreamEvent(StateEvent Event)` (including `ResyncRequiredEvent`); normal `StreamEnd` on stream cancel/daemon stop. No mutation on the client is allowed to implicitly resubscribe. |

#### Daemon control calls and ping

| Call | Reply |
|---|---|
| `StatusCall()` | `StatusReply(DaemonStatusSnapshot Status)` |
| `StopCall(int GraceSeconds, bool CancelActive)` | `StopReply(bool Accepted)` (then shutdown begins) |
| `DrainCall(int TimeoutSeconds)` | `DrainReply(bool Drained)`; if not idle → `ErrorFrame(ApiError("daemon.busy", Details{activeOperationIds, activeCount}))`, drain remains active |
| `CancelDrainCall()` | `ControlOkReply()` |
| `ReloadCall()` | `ReloadReply(string CatalogGeneration, string CatalogDigest, string TrustMode, string ModuleContractVersion, IReadOnlyList<string> ChangedModules)`; failure `catalog.reload-failed` error (old generation remains current) |
| Ping frame | `PongReply(long Nonce)` |

`DaemonStatusSnapshot`: `string DaemonVersion`, `int WireVersion`, `int ApiMajor`, `int ApiMinor`, `string DaemonEpoch`, `int Pid`, `string ModuleContractVersion`, `string CatalogGeneration`, `string CatalogDigest`, `string TrustMode`, `long StateRevision`, `DateTimeOffset StartedAt`, `int ActiveOperations`, `int Connections`, `int ActiveStreams`, `bool Draining`, `DaemonCapabilities Capabilities`, `int MaxFrameBytes`, `int MaxEventHistory`, `int MaxRetainedOperations`, `int MaxInFlightCalls`, `int MaxStreamsPerConnection`.

#### Handshake

```
HelloRequest(
  string Token, int WireVersion, int ApiMajor, int ApiMinor,
  string ClientId, string ClientVersion, string ModuleContractVersion,
  DaemonCapabilities RequiredCapabilities = None,
  string? ExpectedCatalogGeneration = null,
  string? ExpectedCatalogDigest = null,
  string? ExpectedTrustMode = null,
  string? ResumeDaemonEpoch = null)

HelloResponse(
  int WireVersion, int ApiMajor, int ApiMinor, int NegotiatedApiMinor,
  string DaemonVersion, int DaemonPid, string DaemonEpoch,
  string ModuleContractVersion, string CatalogGeneration, string CatalogDigest,
  string TrustMode, long StateRevision, DaemonCapabilities Capabilities,
  int MaxFrameBytes, int MaxEventHistory, int MaxRetainedOperations,
  int MaxInFlightCalls, int MaxStreamsPerConnection, bool Draining)
```

`[Flags] enum DaemonCapabilities : uint { None=0, Queries=1, Plans=2, Operations=4, Prompts=8, Cancel=16, StateWatch=32, OperationWatch=64, DaemonControl=128, Reload=256, Drain=512, ScheduledOperations=1024, ModuleOperations=2048 }`.

`DaemonErrorCodes` (Protocol): `Unavailable="daemon.unavailable"`, `Unauthorized="daemon.unauthorized"`, `ProtocolMismatch="daemon.protocol-mismatch"`, `ApiIncompatible="daemon.api-incompatible"`, `CapabilityUnsupported="daemon.capability-unsupported"`, `FrameTooLarge="daemon.frame-too-large"`, `FrameMalformed="daemon.frame-malformed"`, `Overloaded="daemon.overloaded"`, `ShuttingDown="daemon.shutting-down"`, `ReloadRequired="daemon.reload-required"`, `RestartRequired="daemon.restart-required"`, `UnsupportedMethod="daemon.unsupported-method"`, `ConnectionClosed="daemon.connection-closed"`, `Busy="daemon.busy"` (same literal as new `ApiErrorCodes.DaemonBusy`), `Cancelled="daemon.cancelled"`. `ApiErrorCodes.ModuleContractMismatch="module.contract-mismatch"` added to Product. Domain errors keep `ApiErrorCodes` codes unchanged; server rethrows `ApiException.Error` untouched.

#### JSON contexts / AOT

- `DaemonProtocolJsonContext` explicitly registers all protocol DTOs and every reused Product root (`OperationSummary`, `OperationsQuery`, `Page<OperationSummary>`, `OperationEvent` + 4 derived, `OperationPrompt`, `PromptAnswer`, `StateCursor`, `StateQuery`, `StateEvent` + 3 derived, `EffectPlanView`, `LaunchPlanView`, `ContentPlanView`, `ContentDeploymentPlanView`, `LaunchOutcome`, `ContentApplyOutcome`, `ContentDeploymentResult`, `ContentDeploymentIngestResult`, `ContentPackResult`, `ContentUpdateResult`, `ContentUpdateCheckOutcome`, `Account*Outcome`, `AccountsState`, `AccountBinding`, `SettingsSnapshot`, `SettingView`, `LocalIdentity`, `DoctorReport`, `GameCard`, `OverviewSnapshot`, `GameTarget`, checkpoints, content profile/package/deployment/update/pack types, `LauncherContentDeploymentVerification`, `ApiError`, `ApiDiagnostic`, `NextAction`, `ConsentGrant`, `Effect`, `EffectKind`, `OperationResultContract`, `OperationStatus`, `OperationProgress`).
- `JsonSerializerContext` options match `ApplicationApiJsonContext` (camelCase, ignore null).
- `Re.Daemon.Protocol` and `Re.Daemon.Client` set `<IsAotCompatible>true</IsAotCompatible>`; add a small AOT publish gate (`tools/Re.Daemon.AotProbe/` referencing Protocol+Client, `dotnet publish -p:PublishAot=true` in gate) because `rl` itself publishes single-file R2R, not AOT.
- Guard test scans Protocol DTO source for `JsonElement`, property names matching `*Json`, `Argv`, `RunCommand`, `StartCommand`, `CommandEnvelope`, `payload_json`, `data_json`.

### 1.4 Host/CLI wiring signatures

```csharp
// Re.LauncherHost/LauncherHostOptions.cs (internal)
internal Func<HostRuntime, CancellationToken, Task<int>>? RunDaemon { get; init; }

// Re.LauncherHost/LauncherHost.cs
if (isDaemon)
    return await (options.RunDaemon
        ?? throw new InvalidOperationException(
            "Daemon composition requires LauncherHostOptions.RunDaemon."))(runtime, CancellationToken.None);

// Re.Cli.App/Program.cs
return await LauncherHost.RunAsync(args, LauncherHostOptions.Default with
{
    ConfigurePlatformPlugins = PlatformComposition.Register,
    RunDaemon = (runtime, ct) => Re.Daemon.DaemonProcess.RunAsync(runtime, ct),
});

// Re.Daemon/DaemonProcess.cs
public static Task<int> RunAsync(Re.LauncherHost.HostRuntime runtime, CancellationToken ct);
```
`Re.Daemon` sees `HostRuntime`, `LauncherRuntime`, `GenerationManager`, `HostGeneration`, `ProductPaths` internals through `InternalsVisibleTo`.

---

## 2. Transport, auth, endpoint

### 2.1 Framing, codec, limits, multiplexing

**Header (16 bytes, little-endian):**

| Offset | Size | Field | Rule |
|---|---|---|---|
| 0 | 4 | magic | ASCII `R`,`K`,`D`,`1`; mismatch → `daemon.protocol-mismatch` (or `daemon.restart-required` client-side if stream is non-typed/old-json) |
| 4 | 1 | wireVersion | must equal `1`; else error frame with server version, close |
| 5 | 1 | frameKind | `Hello=1, Call=2, Reply=3, Event=4, StreamControl=5, Error=6, Ping=7, Pong=8`; unknown → error, close |
| 6 | 1 | flags | must be `0`; nonzero → `daemon.protocol-mismatch` |
| 7 | 1 | reserved | must be `0` |
| 8 | 4 | correlationId | `0` for Hello/Error(connection)/Ping/Pong; client-chosen nonzero for unary `Call`; server-assigned `StreamId` for `Event`/`StreamControl`; call id for `Error` |
| 12 | 4 | payloadLength | checked against per-frame-kind max **before allocating**; then `ReadExactly`; trailing bytes/JSON tokens rejected |

- Body: one UTF-8 JSON object (no newline framing, no BOM). No checksum: authenticated local socket/loopback; malformed/truncated body → `daemon.frame-malformed` and close; oversize → `daemon.frame-too-large` and close.
- Codec uses `DaemonProtocolJsonContext.Default.GetTypeInfo<T>()`; `ReadFrameAsync(Stream, FrameKind expectedState, ...)` state machine in session/server; no reflection. Polymorphic discriminator `"type"`.
- **Limits (`DaemonLimits`):** `MaxFrameBytes = 8 MiB`; `MaxControlFrameBytes = 64 KiB` (Hello, Ping/Pong, Error, StreamControl, control calls/replies, Status); `MaxCallFrameBytes = 1 MiB` (regular calls and their unary replies); `MaxLogLineUtf8Bytes = 16 KiB`; `MaxTerminalResultBytes = 1 MiB`; `MaxEventHistory = 512`; `MaxRetainedOperations = 256`; `MaxConcurrentCallsPerConnection = 32`; `MaxStreamsPerConnection = 16`; `MaxConnections = 16`; `MaxStreamQueueFrames = 256`; `MaxStreamQueueBytes = 4 MiB`; `MaxConnectionWriteQueueFrames = 512`; `MaxConnectionWriteQueueBytes = 8 MiB`; `HandshakeTimeout = 10 s`; `PingInterval = 30 s`; `WriteTimeout = 10 s`.
- **Host alignment:** `LauncherRuntime` currently calls `ApplicationCore.CreateAsync(..., ct: ct)` with defaults (history 256, subscribers 128, retention 64) in `src/Re.LauncherHost/LauncherRuntime.cs:84-86`. Either construct with `historyLimit: 512, retention: 256` or have `HelloResponse`/`StatusReply` advertise effective values read from core (single owner; tests assert equality). `OperationCoordinator.Log` must truncate/refuse >16 KiB, and `OperationResultContracts.TrySerialize` must enforce ≤1 MiB (`operation.result-unserializable`) — host/Cut 2 API change.

**Multiplexing/ordering:**
- One TCP/Unix connection per client session; unary calls have client-chosen `uint32` correlation ids (monotonic, skip 0, collision-checked against in-flight); server-assigned `StreamId` avoids collision with unary ids. A `Reply` with `StreamOpenedReply` and `Error` are consumed by the unary pending-call map; `Event`/`StreamControl` by stream map.
- Server: per connection one dedicated writer task drains a bounded `Channel<OutboundFrame>`; frame order on the wire is channel order. Per-stream events are produced in coordinator append order (strictly increasing sequence / state revision). No ordering across streams; replies independent. `HelloResponse` is the first server frame on a connection.
- Client: one reader loop dispatches to pending-call `TaskCompletionSource`s and per-stream bounded channels. Per-stream client channel is bounded (`256`/`4 MiB`); if a consumer stalls, the reader must not block: for operation streams, cancel the stream and complete it with `ApiException(operation.resync-required)`; for state streams, drop pending events and enqueue a synthetic `ResyncRequiredEvent(reason: stream.overflow)` carrying last dropped revision/catalog/epoch, then continue. Server behaves symmetrically: a stalled watcher's stream queue overflowing ends that stream with `StreamControl(StreamError(daemon.overloaded or operation.resync-required))`, never blocking the operation or other streams. Connection write queue overflow → send `daemon.overloaded` error if possible and close connection; client reconnects/resyncs.
- Admission: >32 in-flight unary calls on a connection → `ErrorFrame(daemon.overloaded)` for that call (connection stays); >16 streams/connection → `ErrorFrame(daemon.overloaded)` on the `Watch*Call` (no stream opened); >16 connections → accept, send `ErrorFrame(daemon.overloaded)` with correlation 0, close. Handshake timeout/abandoned connection releases all maps and cancels only stream enumerators.

### 2.2 Endpoint, token, pid, lock; OS differences; single instance

**Pure resolver:** `Re.Product/DaemonEndpointPaths.cs` (`DaemonEndpointPathInfo(RuntimeRoot, Endpoint, TokenFile, PidFile, LockFile, UsesLoopbackRecord)`) is the owner. Precedence: explicit profile/portable root → `ROOK_RL_DAEMON_SOCKET` → Unix `$XDG_RUNTIME_DIR/rook` / `$XDG_DATA_HOME/rook/run` / `$HOME/.local/share/rook/run`; Windows `%LOCALAPPDATA%\rook\run`; never `%APPDATA%`.

**Fix existing drift in `src/Re.Platform.Local/ProductPaths.cs:111-139`:** `DaemonSocket` currently duplicates resolution and disagrees with `DaemonEndpointPaths`:
- `XDG_RUNTIME_DIR`: `ProductPaths` yields `$XDG_RUNTIME_DIR/daemon.sock`; `DaemonEndpointPaths` yields `$XDG_RUNTIME_DIR/rook/daemon.sock`.
- Portable root: `ProductPaths.FromPortableRoot` sets `RuntimeRoot=<root>/run`; `DaemonEndpointPaths` expects `<root>/run/rook/...`.
- `ProductPaths` has no token/lock path and ignores `RL_PORTABLE_ROOT` for daemon resolution in `FromEnvironment` order.

Add `internal DaemonEndpointPathInfo DaemonEndpointInfo` (calls `DaemonEndpointPaths.Resolve` with `ProfileRoot`, `PortableRoot`, env override, XDG/HOME/LOCALAPPDATA; explicit roots win); make `DaemonSocket`, `DaemonPid`, new `DaemonToken`, `DaemonLock` delegate to it; align `RuntimeRoot` for portable/XDG runtime paths (update `ProductPaths`/`DaemonEndpointPathsTests`/read-model tests). `Re.Daemon` and `Re.Daemon.Client` obtain the same info from `runtime.Paths.DaemonEndpointInfo` / `DaemonClientOptions.Paths` — no env re-parsing inside either.

| Concern | Unix (Linux/macOS) | Windows |
|---|---|---|
| Transport | `Socket(AF_UNIX, Stream)` at `Endpoint`; `Listen(16)`; file mode 0600 in runtime dir 0700 | `TcpListener(IPAddress.Loopback, 0)`; publish `daemon.endpoint` JSON `{ "port": N, "token": "<64 hex>", "wireVersion": 1 }`; parent under `%LOCALAPPDATA%\rook\run` (user profile ACL; never roaming) |
| Token | 32 random bytes lowercase hex in `daemon.token` mode 0600 (dir 0700); generated per start; rotates each start | Embedded only in endpoint record, written atomically (temp + `File.Replace`/`File.Move`) with private parent; same 64-hex format |
| Peer identity | Verify peer UID via `SO_PEERCRED` (Linux) / `getpeereid` (macOS) equals `geteuid`; refusal `daemon.unauthorized`; skip only if API unavailable | No peer-uid equivalent; rely on endpoint file token + user profile ACL |
| Lock | `LockFile`=`<Endpoint>.lock`, `FileStream(OpenOrCreate, ReadWrite, FileShare.None)`; keep open for process lifetime | Same `FileShare.None` handle (not `Mutex`: async-safe) |
| Pid | `daemon.pid` record `{pid, startedAtUnixMs, uid}`; verified `SIGTERM`/`SIGKILL` via start-time+uid match | Same file; verified `Process.Kill()` after start-time match |
| Stale endpoint | If `Endpoint` exists but connect refuses: delete once, rebind; if bind fails `AddressAlreadyInUse`, probe and refuse | If endpoint record unreadable/malformed or port refuses: delete record once after lock; bind new ephemeral port |
| Old daemon upgrade hazard | Old `DaemonStartupLock` used `<socket>.startup`, so new `.lock` does **not** exclude a live pre-S4 daemon. Probe old endpoint connect + verified pid **before** recovery and refuse with `daemon.restart-required`/already-running text | Same: probe old endpoint record/port + pid before touching ledger |

**Startup order (`DaemonProcess.RunAsync`):**
1. Resolve `DaemonEndpointInfo`; create `RuntimeRoot` mode 0700 (Unix).
2. Acquire exclusive `LockFile`; on failure write refusal to stderr/log and return 1 **without** touching recovery, socket, endpoint, or pid.
3. Probe live daemon: endpoint connect (Unix/loopback) and verified `PidFile` (`DaemonPidFile.Matches`); if alive → refuse, exit 1.
4. Remove stale endpoint/socket/pid only after the probe proves dead; remove stale socket file (Unix) once before bind.
5. Register legacy component types (`LegacyDaemonStorePlugin`) on `runtime.Host`; `await runtime.EnsureDaemonHostAsync(ct)`.
6. **Recovery under lock:** run one `KernelSession(runtime.Workspace, []).RecoverAsync` (if any in-flight typed/legacy rows exist or host says always), migrate legacy rows (§3.3), then `LauncherRuntime.CreateAsync(runtime, ct)` (which seals new-schema in-flight rows as `RecoveryRequired` and builds the initial generation). Fold kernel recovery summary into sealed operation diagnostics (requires host change §5.3).
7. Load initial generation completely and publish catalog pointer; failure → dispose, release lock, exit 1 with **no** endpoint published.
8. Bind listener; generate token; write token file (Unix) or endpoint record (Windows) atomically; write pid file identity.
9. Start scheduler (`launcher.StartScheduling(daemonCts.Token)`); install SIGTERM/Ctrl-C handler; start accept loop and read loops. `Hello` is served only from here.
10. Shutdown: stop accepting; new connections/calls get `daemon.shutting-down`; finish/error in-flight unary calls; drain streams with `StreamEnd`; bounded wait for active operations (`StopCall.GraceSeconds`, cancel active only if `CancelActive`); stop scheduler; bounded generation disposal; delete endpoint/token/pid only if owned; release lock; return.

**Token propagation:** server writes token only in the private file/record; client reads token file (Unix) or endpoint record (Windows) immediately before handshake and sends `Token` in `HelloRequest`; server compares with `CryptographicOperations.FixedTimeEquals` for equal-length byte arrays; both clear/ignore on mismatch; token never appears in logs, `ApiError.Details`, diagnostics, or exception messages. Missing/invalid token → `ErrorFrame(daemon.unauthorized)` then close, no dispatch. On Windows, connection refused/stale record → client re-reads endpoint once (daemon may have restarted with new port/token).

### 2.3 Handshake, capabilities, version skew

- First frame on every connection must be `Hello(HelloRequest)`, correlationId 0, ≤64 KiB; anything else/ timeout 10 s → close. Server validates in order: frame/header magic/version/flags → token → wireVersion → API major → module contract version → required capabilities → minor negotiation. It sends `HelloResponse` only after all pass; token failures never disclose whether version/caps would otherwise match.
- Negotiation: `NegotiatedApiMinor = min(clientMinor, serverMinor)`; additive minor fields only. Capability requested bits must be subset of server capabilities else `daemon.capability-unsupported`.
- Rejections: `daemon.protocol-mismatch` (header or Hello wireVersion), `daemon.api-incompatible` (API major), `module.contract-mismatch` (compiled `ModuleContract.Version` vs server), `daemon.capability-unsupported`, `daemon.unauthorized`. Error frame uses server's wire version in header; if client cannot parse header version it reports mismatch from the header alone. Client never falls back to old JSON-lines; if the endpoint yields non-`RKD1` bytes or old JSON/EOF before a typed response (pre-S4 daemon), client maps to `ApiException("daemon.restart-required", "The running daemon speaks a pre-typed protocol; stop/restart it.")`.
- `ExpectedCatalogGeneration/Digest/TrustMode` mismatch is **not** a handshake refusal: server replies with actual identity; client sets `NeedsResync`, emits/schedules a resync signal to active state subscribers, and refuses new mutating calls until a resync/snapshot completes (configurable policy: mutating call attempts throw `query.stale-cursor`/`catalog.changed`-style `ApiError` or client performs resync automatically; explicit decision: reads/plans allowed, operation starts and single-step mutations throw `ApiException(ApiErrorCodes.ConsentPlanMismatch or query.stale-cursor)`? Use `daemon.reload-required` with details actual/expected and require client refresh). Reads/plans use fresh server identity per call.
- Reconnect handshake: client stores last `DaemonEpoch`, `StateRevision`, catalog identity; sends `ResumeDaemonEpoch`/`Expected*`. If `DaemonEpoch` differs, client treats all cached state/cursors as stale and lets the re-opened `WatchStateCall` with the old cursor receive server `ResyncRequiredEvent(epoch.changed)` (server `StateHub.ResyncReason` handles epoch first).

### 2.4 Deleted vs reused JSON-lines pieces

**Deleted permanently in Cut 3 (C#):** `DaemonProtocol.cs` (`DaemonFrame`, `DaemonRequest` flat verb fields, `DaemonCommandResult`, `DaemonCommandProgress`, `DaemonPrompt`, `DaemonCommandField`, `DaemonCommandDiagnostic`, `DaemonOpSummary`, `DaemonErrorCode`, `BoundedLineReader`), `DaemonServer.cs`, `DaemonClient.cs`, `DaemonGateway.cs` (`DaemonLifecycle`, `DaemonStatus`), `DaemonEndpoint.cs`, `DaemonStartupLock.cs`, `DaemonPidFile.cs` (old copy), `CommandSessionHost.cs` (argv child spawning, prompt stream parsing), `CommandEnvelope.cs`, `CommandHistory.cs`, `OperationLedger.cs`, `OperationSession.cs`, `OperationSessionHost.cs`, `OperationEventHub.cs`, `DaemonRecovery.cs`, `DaemonBackground.cs`, `IDaemonLauncher.cs`, `LegacyDaemonWireHost.cs`, `DaemonComposition.cs`, `ProcessDaemonLauncher.cs`, `DaemonCommandHistory.cs`, old `StoreOperationLedger`/`StoreCommandHistory`.
**Reused ideas, re-implemented (no shared JSON/line code):** FileShare.None startup lease (now `DaemonLockFile` on `DaemonEndpointPaths.LockFile`), atomic endpoint write/read/delete-if-owned (`DaemonEndpointStore`, extended `WireVersion`), pid identity/verified signal (`DaemonPidFile` moved), stale-socket probe+replace (`DaemonServer.BindEndpointAsync` logic → listener bind), token `FixedTimeEquals`, detached spawn shell shapes (`ProcessDaemonLauncher` → `DaemonProcessLauncher`), `DaemonClient.IsListeningAsync` probe → client endpoint probe.
**Reused unchanged:** `Re.Product.Api` contracts, `ApiError`/`ApiDiagnostic`/`ApiException`/`ApiRedaction`, `OperationEvent`/`StateEvent` polymorphic records, `OperationResultContract`/`OperationResultContracts`, `ApplicationApiJsonContext`, `DaemonEndpointPaths`. Frozen contract-4 `Re.Module.Contracts/Application/DaemonContracts.cs` (`DaemonRequest`), `SubmitContracts.cs` (`SubmitSpec`, `SubmitResolution`, `DaemonSubmitResolver`, `OperationTerminal`), `IModuleBuilder.AddDaemonHandler`, and `Re.Application/TypeForwards.cs` entries remain for ABI until S5 contract-5 atomic deletion; no new daemon references them.

### 2.5 Reconnect / replay / resync / shutdown semantics

- **Client connection manager** holds one connection per `DaemonClient`; lazy connect on first call; single-flight reconnect; bounded backoff (100 ms → 2 s, max 5 attempts within caller CT). On connection loss: fail pending unary calls; only **retryable** calls are retried automatically after reconnect: reads (`Get*`, `Query*`, `Plan*`, `Check*`, `Verify*`, `Status`), stream opens (`Watch*` reopened from last cursor/sequence), and operation starts (reused `IdempotencyKey`; same fingerprint returns `AlreadyRunning`). Single-step mutations (`Set*`, `Reorder*`, `Sort*`, `Rename*`) are **not** auto-retried; caller gets `ApiException(daemon.connection-closed)`.
- **Operation watch:** proxy enumerator tracks last received sequence; on connection drop reconnects and reopens `WatchOperationCall(opId, lastSequence)`. Server replays retained events then tails. If server responds `StreamError(operation.resync-required)` (history trimmed), proxy throws `ApiException(operation.resync-required)` (matches in-process `WatchOperationAsync` behavior). Sequence gap observed in a stream → cancel/reopen from last good sequence; if still gap/resync → throw. Terminal `OperationFinishedEvent` is always delivered then `StreamEnd`.
- **State watch:** proxy tracks cursor from events (`Revision`, `CatalogGeneration/Digest` from `CatalogChangedEvent`, `DaemonEpoch`); reconnect reopens `WatchStateCall(lastCursor, filter)`; old cursor after epoch/catalog/revision changes yields server `ResyncRequiredEvent` (`epoch.changed`, `catalog.changed`, `cursor.out-of-range`, `history.trimmed`, `state.external-write`, `stream.overflow`). Client passes `ResyncRequiredEvent` through to consumers unchanged; it does not silently resubscribe.
- **Shutdown/drain/reload:**
  - `StopCall(GraceSeconds, CancelActive)`: server marks stopping; rejects new connections/calls with `daemon.shutting-down`; replies to in-flight unary calls (or errors them `daemon.shutting-down`); does not accept new starts; if `CancelActive`, cooperatively cancels all live operations (`core.Operations.CancelOperationAsync`); waits up to grace; uncompleted operations remain durable in-flight and are sealed `RecoveryRequired` on next start; detached game sessions (process-session store) survive; scheduler stopped; bounded generation disposal; endpoint/pid/lock removed if owned.
  - Signals (SIGTERM/Ctrl-C): same path with default `GraceSeconds=10`, `CancelActive=false`.
  - `DrainCall`: sets daemon-level drain + `HostGeneration.BeginDrain()`; new operation starts get `daemon.busy`; queries/plans/watch/settings continue; if not idle after timeout → `ErrorFrame(daemon.busy)` with active operation ids and drain **stays** active until `CancelDrainCall` or stop. Reload while draining must preserve drain (apply `BeginDrain` to the new generation) or be refused; explicit decision: preserve — `DaemonProcess` tracks `_draining` and marks each newly initialized/reloaded generation draining.
  - `ReloadCall`: calls `GenerationManager.ReloadAsync` on the open listener; old generation retires with active leases; new requests use new generation; `StateHub.PublishCatalog` emits `CatalogChangedEvent`; failure returns `catalog.reload-failed` and keeps old generation/connection. Trust-mode setting changes go through generation `SetSettingAsync` → `ReloadForTrustAsync` and the API publishes the catalog event after commit; server never duplicates publication.

---

## 3. Server/client behavior

### 3.1 `Re.Daemon` process/lifecycle and routing

`DaemonProcess` owns listener, auth, connection/session table, `GenerationManager` control, startup/shutdown, `DaemonStatusSnapshot` composition. It does not own the coordinator, store, scheduler logic, or generation factory (host owns those).

Routing table per call:

| Call family | Target | Lease/notes |
|---|---|---|
| `QueryOperations`, `GetOperation`, `WatchOperation`, `CancelOperation`, `AnswerPrompt`, `GetOperationOutcome` | `launcher.Core.Operations` (process coordinator implements `IOperationsApi`) | Generation-independent; works during reload/drain for old operations. No generation lease. |
| `WatchState` | `launcher.Core.State.WatchAsync(cursor, filter, ct)` | Process state hub; no generation lease. |
| Overview/games/content/accounts/settings queries, plans, single-step mutations, operation starts | `generations.Current.Api` (resolve current pointer **per call**, never cache API hardware across requests) | Operation-returning calls return `OperationHandle<T>`; `HostGeneration`/`LeasedApplicationApi` holds a `GenerationLease` until terminal (existing behavior). Queries/plans/single-step calls must hold a short call lease via host fix (§5.3). |
| `Status/Stop/Drain/CancelDrain/Reload` | `DaemonProcess` + `GenerationManager` | Status computes `ActiveOperations` from coordinator/store (non-terminal count), not `ActiveLeases` after leases cover queries. |
| `Hello/Ping` | connection/session | Before open: only Hello accepted; after open: Ping→Pong. |
| Unknown call discriminator | `ErrorFrame(daemon.unsupported-method, Details{method})` | Connection stays open; no exception. |

Start call dispatch: server deserializes call, invokes `generation.Api.<method>(..., idempotencyKey, callCt)`; on success returns `OperationStartedReply(handle.OperationId, handle.AlreadyRunning, summaryFromHandleOrGetOperation)`. Server must not enumerate `handle.Watch`; coordinator events come from watch calls. If the caller disconnects during a start call after the operation row was created, operation continues. Plan/consent validation and re-plan happen inside generation API under `EffectPlanner` + `TrustGate`; server only maps `ApiException`.

`GetOperationOutcomeCall`: server calls `core.Operations.GetOperationOutcomeRecordAsync(id, callCt)` (new non-generic API, waits while live), converts canonical payload+contract to `OperationResultValue` via source-gen context; if missing → `Found=false`; unknown contract → `Found=true, Value=null` with contract as stored; mismatch with `ExpectedContract` does not throw server-side (client produces `operation.result-unsupported`). Caller CT cancellation cancels only the wait; operation continues.

Prompt handling:
- Prompt events come from coordinator (`OperationPromptEvent`) with `Secret` default stripped and redaction already applied.
- `AnswerPromptCall` invokes core coordinator; errors `prompt.not-found`, `prompt.stale`, `prompt.invalid-answer`, `operation.finished`, `operation.not-found` pass through as `ApiError` on `ErrorFrame`. Secret `PromptAnswer.Text` is sent only in the call body; server never logs/echoes it, never stores it; coordinator keeps it in host memory for redaction only. After daemon restart pending prompts are gone; operations are `RecoveryRequired`; later answers return `operation.finished`.
- Disconnect never cancels operations or clears prompts; only `CancelOperationCall` or `Stop(CancelActive=true)` cancels. `CancelOperationCall` maps `CancelResult(Accepted=false, code=operation.finished)` as a successful `CancelReply`, not an error.

Backpressure: see §2.1; stream pump per stream reads `IAsyncEnumerable` with a `CancellationTokenSource` cancelled on `StreamCancel`, connection close, or queue overflow; writer loop owns socket writes and flush policy (flush after draining currently available frames, on control/error, and at least every frame batch; Unix `Socket.NoDelay`/TCP `NoDelay=true`).

### 3.2 Generation manager, trust reload, scheduler ownership

- Server calls `LauncherRuntime.CreateAsync` under startup lock; `GenerationManager.InitializeAsync` publishes initial catalog and exposes `Current`.
- `ReloadCall` → `Generations.ReloadAsync(daemonCt)`; `Drain` → `Generations.DrainAsync(timeout, ct)` + daemon-level flag; `CancelDrain` → `Generations.CancelDrain()` + clear flag; `Status` reads `Current` identity + `Core.State.Snapshot()` + `Current.IsDraining`.
- Trust setting change: server dispatches `SetSettingCall` to `Current.Api`; `SettingsApi` calls wired `ReloadCatalog` → `GenerationManager.ReloadForTrustAsync`; catalog event published by `SettingsApi` after reload result validation; on failure/rollback typed `catalog.reload-failed`. Requires Cut 2 review blockers 1/7/8 fixed.
- Scheduler: `DaemonOperationScheduler` stays in `Re.LauncherHost`, one per `HostGeneration`, started by `DaemonProcess` via `launcher.StartScheduling(daemonCts.Token)` after endpoint readiness; `GenerationManager.ReloadCoreAsync` starts scheduler on the new generation and `HostGeneration.Retire` stops the old; `DaemonProcess` shutdown stops before lease drain. `Re.Daemon` only controls start/stop timing; no scheduler in client/CLI one-shot.

### 3.3 Durable recovery and legacy rows

- Typed operations: `OperationCoordinator.RecoverAsync` seals non-terminal rows as `RecoveryRequired` with `operation.interrupted` terminal event, clears prompts/subscribers, restores retained terminal history/idempotency; no replay.
- Kernel effects: run `KernelSession.RecoverAsync` once under startup lock **if any in-flight rows exist** (typed or legacy) or as host recovery hook; fold summary into sealed operation diagnostics (`Details{operationId, kernelRecovery}`). Must not be gated on legacy rows (Cut 2 review blocker 3).
- Legacy rows: keep exact old shapes (`re.daemon/operation`, `re.daemon/command-history`, schema 1) in `Re.Daemon/Legacy/LegacyDaemonRecords.cs` + `LegacyDaemonStorePlugin` registered by `DaemonProcess` before `EnsureDaemonHostAsync`. Startup migration:
  - For each `re.daemon/operation` in-flight row: create sealed terminal operation in new store (`StartAsync` then `CompleteAsync`, idempotency key `"legacy:" + oldId`, kind/title/startedAt from old row, `ResultContract = new("")`, terminal `RecoveryRequired`, error `operation.interrupted`, diagnostics naming legacy import), then delete old row. Idempotent if crash mid-way (existing key prevents duplicate).
  - Discard `re.daemon/command-history` rows (delete, no reconstruction).
  - Never reconstruct old command sessions as new typed operations. After all rows gone, legacy plugin/rows are dead code eligible for Cut 4 cleanup; keep `SqliteStoreRevisionProbe` exclusions until then.
- `SqliteStoreRevisionProbe` excludes operation/idempotency/legacy kinds so ledger writes do not self-trigger resync; external CLI/module writes trigger `ResyncRequiredEvent(state.external-write)` (already tested).

### 3.4 `Re.Daemon.Client` architecture

```
src/Re.Daemon.Client/
  DaemonClientOptions.cs     // DaemonEndpointPathInfo Paths, string ClientId, string ClientVersion,
                             // string ModuleContractVersion, DaemonCapabilities RequiredCapabilities,
                             // TimeSpan ConnectTimeout, IDaemonProcessLauncher? Launcher,
                             // bool AutoStart, TimeSpan AutoStartTimeout=10s
  DaemonConnection.cs        // socket/loopback connect, Hello handshake, read loop, writer channel,
                             // pending unary map, stream maps, frame codec use, error mapping
  DaemonClient.cs            // IApplicationApi + IDaemonControl; lazy connection; typed calls
  DaemonOperationHandle.cs   // proxy handle/outcome decode/watch
  DaemonConnectionManager.cs // reconnect/backoff/single-flight/resync state
  DaemonOperationResultCodec.cs // OperationOutcomeReply <-> OperationOutcome<T>, contract checks
  IDaemonControl.cs          // Status, Start, Stop, DrainForUpdate, CancelDrain, Reload, EnsureRunning
  DaemonClientStatus.cs      // local Listening/Pid/PidAlive/Endpoint + optional DaemonStatusSnapshot
  DaemonProcessLauncher.cs   // single detached `rl daemon run` spawn (moved ProcessDaemonLauncher logic)
  IDaemonProcessLauncher.cs
  DaemonLifecycle.cs         // AlreadyRunning, Started, StartTimedOut, NotRunning, Stopped, Signalled, StalePid, RestartRequired
```

- `DaemonClient : IApplicationApi, IDaemonControl, IAsyncDisposable`. Every `IApplicationApi` method builds its `DaemonCall` and awaits `DaemonConnection.CallAsync<TReply>`; start methods call `ResolveIdempotencyKey` locally (`act_...`), pass it in the call, and reuse on retry; on reply construct `OperationHandle<T>`:
  - `Completion`: lazy cached task calling `GetOperationOutcomeAsync<T>(OperationId)` (which sends `GetOperationOutcomeCall` with `OperationResultContracts.For(typeof(T))`; server waits while live). Decode `OperationOutcomeReply` to `OperationOutcome<T>`; contract mismatch/unregistered type → outcome with `Status=Failed`, `Error=operation.result-unsupported`, diagnostics merged (matching in-process). Unknown operation for a started handle → `Completion` throws `ApiException(operation.not-found)` (explicit choice; explicit `GetOperationOutcomeAsync<T>` returns null when `Found=false`). Transport failure after retry exhaustion throws `ApiException(daemon.unavailable/connection-closed)`.
  - `Watch(afterSequence, ct)`: lazy `IAsyncEnumerable<OperationEvent>` over `WatchOperationCall` with reconnect/replay; gaps reopen from last sequence; `StreamError(operation.resync-required)` → `ApiException`; `operation.not-found` → `ApiException`.
- `WatchOperationAsync` / `WatchStateAsync` use the same stream machinery; `WatchStateAsync` passes `ResyncRequiredEvent` through.
- `IDaemonControl`:
  - `GetStatusAsync`: reads endpoint/token/pid locally; if listening, handshakes and sends `StatusCall`; returns `DaemonClientStatus(Listening, Pid?, PidAlive, Endpoint, Snapshot?, IncompatibleReason?)`. If endpoint yields non-`RKD1`, returns `IncompatibleReason=daemon.restart-required` rather than throwing, so `rl daemon status` can present the skew. Missing daemon → `Listening=false` (successful read).
  - `StartAsync`: if listening → `AlreadyRunning`; otherwise single-flight `IDaemonProcessLauncher.StartAsync` (spawns `rl daemon run` detached once with `--profile`/`--root`, logging to `<runtimeRoot>/daemon.log`, stdin `/dev/null`); polls endpoint + handshake up to 10 s → `Started`/`StartTimedOut`. Never spawned per operation.
  - `StopAsync(graceSeconds, cancelActive)`: sends `StopCall`; waits for endpoint to stop answering; on timeout/old-protocol, reads pid identity and only signals if `DaemonPidFile.Matches` (`Stopped`/`Signalled`/`StalePid`/`RestartRequired`); absent daemon → `NotRunning`.
  - `DrainForUpdateAsync(timeout)`: sends `DrainCall`; `daemon.busy` error → throws `ApiException` with active ids (or returns busy result; choose `ApiException` with code `daemon.busy` and details `activeOperationIds`); `CancelDrainAsync`; `ReloadAsync` → `ReloadReply` or `ApiException(catalog.reload-failed)`.
  - `EnsureRunningAsync`: used by `--background`/autostart policy when configured; one spawn per lifecycle.

---

## 4. CLI cutover

### 4.1 Files rewritten / modified

| File | Change |
|---|---|
| `src/Re.Cli.App/DaemonProductPlugin.cs` | Rewrite: `DaemonProductPlugin(IApplicationApi api, IDaemonControl control, bool machineReadable) : IPlugin`; keep `PluginId("re.daemon")`; remove `builder.Component<DaemonOperationRecord/DaemonCommandHistoryRecord>()`; export `IDaemonOperations` → `DaemonOperationsPresenter`; delete `DaemonOperationsAdapter` argv/probe logic and all `DaemonGateway`/`DaemonRequest`/`DaemonBackground` references. |
| `src/Re.Cli/Commands/Product/DaemonCommands.cs` | Keep `IDaemonOperations : IProductOperations` and commands `daemon.start/stop/status`, `ops.list`, `daemon.cancel`, `attach`; delete `DaemonProbeCommand`/`DaemonProbeInput`; update descriptions (no probe, no old socket wording). Command IDs and output payloads (`LauncherDaemonStatusView`, `LauncherOperationListView`, `LauncherOperationSummaryView`) stay for CLI-surface compatibility; update command-surface snapshot tests/read-model seed if `daemon.probe` disappears. |
| `src/Re.Cli.App/PlatformComposition.cs` | Remove `composition.DaemonGateway` requirement. Create one lazy `DaemonClient` per active CLI process from `composition.Paths.DaemonEndpointInfo` + `Environment.ProcessPath` + `paths.RuntimeRoot/daemon.log` + profile/portable roots; pass as `IApplicationApi` and `IDaemonControl` to `DaemonProductPlugin` and `ProductUpdateService` (typed `IDaemonControl` replaces `daemonStatus`/`activeOperations`/`restartDaemon` delegates). Register plugin as today. |
| `src/Re.Cli.App/ProductUpdateService.cs` | Replace `Func<CancellationToken, Task<DaemonStatus>> daemonStatus`, `activeOperations`, `restartDaemon` params with `IDaemonControl? daemon` (update `src/Re.Cli.App/PlatformComposition.cs:85-100`); `RestartDaemonIfIdleAsync` (`:634-680`) uses `GetStatusAsync` (`ActiveOperations`, `Draining`, `DaemonEpoch`), `DrainForUpdateAsync`, `StopAsync`, `StartAsync`; if drain returns `daemon.busy` → defer with active ids; old/incompatible daemon → "restart required"; never kill active work. |
| `src/Re.LauncherHost/LauncherHostOptions.cs` | Add `Func<HostRuntime, CancellationToken, Task<int>>? RunDaemon`. |
| `src/Re.LauncherHost/LauncherHost.cs` | Daemon branch calls `options.RunDaemon` instead of `DaemonComposition.RunAsync`. |
| `src/Re.LauncherHost/LauncherComposition.cs` | Drop `DaemonGateway` parameter/property; optionally add `IApplicationApi?` one-shot ephemeral API for CLI adapters. |
| `src/Re.LauncherHost/ActiveComposition.cs` | Delete `DaemonGateway`/`ProcessDaemonLauncher` creation and `services.Provide(daemonGateway)` (`:41-70`, `:135`); keep `ReCliPlugin`/CLI-only isolated worker hooks. Build `ApplicationRuntime.Create(deps, store: null)` ephemeral API if CLI plugins consume `IApplicationApi` (see §4.2). |
| `src/Re.LauncherHost/HostRuntime.cs` | `EnsureDaemonHostAsync` required component list only new `StoreOperationStore.ComponentIds`; remove legacy ids. |
| `src/Re.LauncherHost/OperationStoreHostPlugin.cs` | Register only `StoredOperationRecord`, `StoredOperationIdempotency`. |
| `src/Re.LauncherHost/DaemonOperationScheduler.cs` | Keep in host (per-generation); no wire changes. |
| `src/Re.Platform.Local/ProductPaths.cs` | Add `DaemonEndpointInfo`; derive `DaemonSocket`/`DaemonPid`/`DaemonToken`/`DaemonLock` from `DaemonEndpointPaths`; fix XDG/portable root path drift. |
| `src/Re.Product/Api/ApplicationApiContracts.cs` | Add `ApiErrorCodes.DaemonBusy = "daemon.busy"`, `ApiErrorCodes.ModuleContractMismatch = "module.contract-mismatch"` (update `PublicApi.Re.Product.txt` deliberately). |
| `src/Re.Application/Api/OperationCoordinator.cs` | Add non-generic `GetOperationOutcomeRecordAsync`/outcome wait; enforce log-line/result-size bounds (or in `OperationResultContracts`). |

### 4.2 One-shot CLI in-process ephemeral `ApplicationApi`

- `ActiveComposition` already loads one generation/services and runs CLI plugins directly. For any CLI code that consumes `IApplicationApi`, create `ApplicationRuntime.Create(dependencies, store: null)` with `InMemoryOperationStore` (fresh `DaemonEpoch`), `RequireCatalogReload = false`, `ReloadCatalog = null`, and dependencies built from the active generation services (same shape as `LauncherGenerationFactory.BuildDependencies`, without daemon `ReloadCatalog`). It never touches `re.application/operation` rows. Durable writes from modules/CLI go through the shared SQLite store; the daemon's `SqliteStoreRevisionProbe` observes the mutation and emits `state.external-write` resync.
- CLI daemon lifecycle/ops/attach commands are presenters over `Re.Daemon.Client` only; they never instantiate a daemon and never spawn `rl` children. `--background` (when wired to typed commands) calls an idempotent start call on `IApplicationApi`; no `SubmitCommandAsync(argv)` and no daemon-side `rl` spawn.

### 4.3 Presenter mapping

- `daemon start` → `IDaemonControl.StartAsync`, then `GetStatusAsync`; fields Daemon/Socket/Pid; `LauncherDaemonStatusView` payload (not-running still exit 0).
- `daemon stop` → `StopAsync(grace:10, cancelActive:false)`; map `NotRunning`→"not running" success, `Stopped`/`Signalled`, `StalePid`→failure text, `RestartRequired`→actionable stop/restart message.
- `daemon status` → `GetStatusAsync`; fields Running/Daemon/Socket/Pid [stale]/Version/Protocol/API/Catalog/Trust/Draining/Skew (compare client version + `ModuleContract.Version` + wire/API major); payload `LauncherDaemonStatusView`; no daemon running is successful read with Next `rl daemon start`.
- `ops list` → `api.QueryOperationsAsync(new OperationsQuery(IncludeFinished:true, Page:new PageRequest(Limit:200)))`; empty/no-daemon treated as successful empty read (probe `GetStatusAsync` first or catch `daemon.unavailable` when not listening); present fields/table/`LauncherOperationListView`; if `Page.NextCursor != null`, include bounded "more operations" hint (cursor is opaque).
- `daemon cancel <id>` → `api.CancelOperationAsync(id)`; `CancelResult.Accepted`/`Code`/`Message` mapped; typed `ApiException` codes mapped to failure.
- `attach <id> [--follow]` → `api.GetOperationAsync(id)` for bounded snapshot/`--json` non-follow; `--follow` (or default interactive tail) enumerates `api.WatchOperationAsync(id, 0, ct)` and renders progress/log events until `OperationFinishedEvent`/Cancellation; detach (Ctrl-C) leaves op running; `StreamError(operation.resync-required)` maps to a failure/fields explaining history trimmed; `operation.not-found` maps to "No operation '<id>' is hosted."; prompts are shown as log lines; attach does not answer prompts.

### 4.4 Exact files to delete (current paths)

**Source:**
- `src/Re.Application/Operations/DaemonProtocol.cs`
- `src/Re.Application/Operations/DaemonServer.cs`
- `src/Re.Application/Operations/DaemonClient.cs`
- `src/Re.Application/Operations/DaemonGateway.cs`
- `src/Re.Application/Operations/DaemonEndpoint.cs`
- `src/Re.Application/Operations/DaemonStartupLock.cs`
- `src/Re.Application/Operations/DaemonPidFile.cs` (logic moved to Protocol)
- `src/Re.Application/Operations/DaemonBackground.cs`
- `src/Re.Application/Operations/IDaemonLauncher.cs`
- `src/Re.Application/Operations/CommandSessionHost.cs`
- `src/Re.Application/Operations/CommandHistory.cs`
- `src/Re.Application/Operations/CommandEnvelope.cs`
- `src/Re.Application/Operations/OperationLedger.cs`
- `src/Re.Application/Operations/OperationSession.cs`
- `src/Re.Application/Operations/OperationSessionHost.cs`
- `src/Re.Application/Operations/OperationEventHub.cs`
- `src/Re.Application/Operations/DaemonRecovery.cs`
- `src/Re.LauncherHost/LegacyDaemonWireHost.cs`
- `src/Re.LauncherHost/DaemonComposition.cs` (replaced by callback in `LauncherHost.cs`)
- `src/Re.LauncherHost/ProcessDaemonLauncher.cs` (logic moved to `Re.Daemon.Client/DaemonProcessLauncher.cs`)
- `src/Re.LauncherHost/DaemonCommandHistory.cs`
- Legacy component records `DaemonOperationRecord` (in removed `OperationLedger.cs`) and `DaemonCommandHistoryRecord` (in removed `DaemonCommandHistory.cs`); exact old shape retained only under `src/Re.Daemon/Legacy/LegacyDaemonRecords.cs` for migration.

**Tests:**
- `tests/Re.Application.Tests/DaemonCommandTests.cs` (delete; replaced by typed daemon tests)
- `tests/Re.Cli.Tests/DaemonStatusPayloadTests.cs` (rewrite against fake `IApplicationApi`/`IDaemonControl`, not `DaemonGateway`)
- Any other tests constructing `DaemonGateway`/`DaemonServer`/`DaemonRequest`/`DaemonFrame`/`DaemonCommandHistoryRecord` (e.g., `tests/Re.Cli.Tests/UpdateTests.cs`, `tests/Re.Cli.Tests/LauncherHostTests.cs` daemon expectations) — rewrite/update.
- Keep: `tests/Re.Cli.Tests/DaemonInvocationTests.cs`, `tests/Re.Cli.Tests/LauncherGenerationTests.cs` + fixture (extend for server), `tests/Re.Application.Tests/Api/DaemonEndpointPathsTests.cs` (extend), `tests/Re.Application.Tests/Api/OperationStoreLedgerTests.cs`, `tests/Re.Application.Tests/Api/StateEpochAndExternalMutationTests.cs`.

**Remaining until Cut 4 (not deleted in Cut 3):** `daemon/**` Rust crate (`daemon/Cargo.toml`, `Cargo.lock`, `build.rs`, `src/main.rs`, `backend.rs`, `rook_launcher.rs`, `tests.rs`, `.cargo/`, `README.md`), `protocol/rook/v1/launcher.proto`, `apps/desktop/lib/src/protocol/**` + `grpc_launcher_gateway.dart`/`launcher_gateway.dart`/Flutter screens, `docs/gui-contract.md`, packaging/gate scripts `scripts/check-desktop-daemon.sh`, `check-daemon-attach.sh`, `check-daemon-hot-reload.sh`, `scripts/desktop*`, `gate.sh` Cargo/desktop steps, `workspace/workspace.json`/CI Rust entries, `installer/rook.iss` `rookd`, and contract-4 `src/Re.Module.Contracts/Application/DaemonContracts.cs`, `SubmitContracts.cs`, `IModuleBuilder.AddDaemonHandler`, `Re.Application/TypeForwards.cs` entries, plus CLI payload types (`LauncherDaemonStatusView`, `LauncherOperationListView`) until CLI/desktop contract cleanup. Note: `daemon/` Rust speaks the old JSON-lines wire; deleting old C# wire breaks `rookd` immediately, so **Cut 3 and Cut 4 must land same train** unless the guarded legacy ingress below is used.

### 4.5 Legacy strategy vs same-train deletion (recommendation + guard)

**Recommendation: same-train deletion (Cut 3 + Cut 4 atomic release train), no legacy listener.** It removes the argv child spawner, the second ledger, and dual-protocol risk outright; Flutter/Dart and Rust/proto are already scheduled for deletion and must not be ported. Release train = merge Cut 3 server/client/CLI cutover together with deleting `daemon/`, `protocol/rook/v1/launcher.proto`, Dart protocol/gateway and packaging hooks in the same release; no external release between them.

**If an interim main cannot delete Flutter yet:**
- Do **not** sniff protocols on `daemon.sock` and do **not** bind old JSON-lines on the typed endpoint. Bind a frozen legacy ingress only on a separate path `<RuntimeRoot>/daemon.legacy.sock` (Unix) / `daemon.legacy.endpoint` (Windows), launched only when `RL_LEGACY_DAEMON_WIRE=1` is set by the desktop launcher for `rookd`; patch the desktop launcher (not the new client) to set `ROOK_RL_DAEMON_SOCKET` to that path for `rookd`.
- Legacy ingress must live only in `src/Re.Daemon/Legacy/**` (or a separate `Re.Daemon.LegacyIngress` project referenced only by `Re.Cli.App` when the env flag is set), never referenced by `Re.Daemon.Protocol`, `Re.Daemon.Client`, `Re.Application`, or the host generation path. It must project old `submit`/`list`/`attach`/`cancel`/`status` requests onto the one `ApplicationCore` coordinator and must not create a second ledger, second history, or spawn `rl` children. Old `Command`/argv RPCs cannot be faithfully implemented without in-process CLI dispatch (which reintroduces `Re.Cli` into the daemon and breaks the no-CLI rule), so this path is acceptable only for clients that use typed/status/list/attach/cancel operations, or as a temporary bridge whose gaps are documented; the old `CommandSessionHost` argv path is deleted regardless.
- **Removal guard:** `scripts/check-architecture.sh` fails if any `src/Re.Daemon*/Legacy` file is referenced from Protocol/Client/Application, if any `src` file outside the guarded legacy project matches `DaemonServer|OperationSessionHost|OperationEventHub|CommandSessionHost|OperationLedger|DaemonRecovery|DaemonGateway|DaemonBackground|DaemonProtocol|LegacyDaemonWireHost`, or if `Re.Application`/`Re.Daemon`/`Re.LauncherHost` contain `Process.Start`/`ProcessStartInfo`/`CommandSessionHost` (except `ActiveComposition.CreateIsolatedInvoker` CLI-only and `Re.Daemon.Client/DaemonProcessLauncher` app-autostart). The legacy ingress project is added to the Cut 4 deletion checklist with a test that the build without `RL_LEGACY_DAEMON_WIRE` never binds `daemon.legacy.*`.
- Release gate: `workspace/` train checklist requires Cut 3 and Cut 4 slices merged before tagging; no release with both new typed endpoint and Rust `rookd` on the same socket.

---

## 5. Ordered implementation sub-slices, tests, dependencies/risks

### 5.1 Sub-slices (compile-safe order, file ownership, gates)

| Slice | Owner/files | Content | Gate |
|---|---|---|---|
| **0. Host/API prerequisites (coordinate with S4Cut2Fix)** | `Re.LauncherHost.csproj`, `LauncherHostOptions.cs`, `LauncherHost.cs`, `Re.Application.csproj`, `OperationCoordinator.cs`, `StateHub.cs`, `GeneratorManager.cs`/`HostGeneration.cs`/`LauncherRuntime.cs` (minimal accessors/leases/shutdown/recovery), `Re.Platform.Local/ProductPaths.cs`, `Re.Product/Api/ApplicationApiContracts.cs`, `OperationResultContracts.cs` | InternalsVisibleTo; `RunDaemon` callback; non-generic outcome record accessor; lease all API calls; kernel recovery once under lock before initial generation load; bounded shutdown; `ApiErrorCodes.DaemonBusy`/`ModuleContractMismatch`; core limits/log/result bounds; `ProductPaths.DaemonEndpointInfo`; trust-rollback/reload/dispose/activation fixes from Cut 2 review | Existing test suites green; new `DaemonEndpointPaths`/ProductPaths parity tests; no daemon projects yet |
| **1. Protocol assembly** | `src/Re.Daemon.Protocol/**`, `tests/Re.Daemon.Tests/Protocol/**`, `rook.slnx` | Header/codec, DTO unions, result value union, handshake/caps/codes/limits, source-gen context, endpoint/pid/lock primitives, codec/AOT/guard tests | Protocol build + tests; AOT probe publish; source-scan guard |
| **2. Server + client assemblies** | `src/Re.Daemon/**`, `src/Re.Daemon.Client/**`, `tests/Re.Daemon.Tests/Daemon*/**` | `DaemonProcess`, listener/auth/session/dispatch/stream/control, recovery/legacy migration, scheduler start/stop; `DaemonClient`, connection manager, control/launcher, proxy; real-socket tests against `LauncherRuntime` fixture. `LauncherHost` daemon path still old (`DaemonComposition`) so existing CLI behavior unchanged. | New daemon tests green; old tests green; no new `Process.Start` guards |
| **3. Cutover + legacy deletion (atomic behavior slice; same commit/train with Cut 4 or guarded legacy)** | `Re.Cli.App/Program.cs`, `PlatformComposition.cs`, `DaemonProductPlugin.cs`, `ProductUpdateService.cs`; `Re.Cli/Commands/Product/DaemonCommands.cs`; `Re.LauncherHost/LauncherHost.cs`, `LauncherComposition.cs`, `ActiveComposition.cs`, `HostRuntime.cs`, `OperationStoreHostPlugin.cs`; delete old stack files (§4.4); rewrite/delete tests | Wire `RunDaemon`; new presenter; typed control in update service; delete old JSON-lines/server/client/ledger/command host/legacy bridge/process launcher/history; migration plugin; update tests/baselines | Full `gate.sh --app-only` green; real daemon roundtrip matrix; `check-architecture.sh` updated; no old symbols remain |
| **4. Cleanup + guards + docs** | `scripts/check-architecture.sh`, `gate.sh` test list, `tests/test-baseline.txt` (regenerated via script), `docs/architecture.md`/daemon note if added, delete legacy migration code if old rows drained (or leave frozen until Cut 4) | Architecture guards, AOT probe in gate, legacy-row migration tests, remove stale docs claims; `Workspace` train note | Gate green; manual smoke `rl daemon start/status/ops list/attach/stop` |
| **5. Cut 4 coordination (separate, same release train)** | delete `daemon/`, `protocol/rook/v1/launcher.proto`, `apps/desktop/lib/src/protocol/**`, `grpc_launcher_gateway.dart`, Flutter argv screens, scripts/packaging/hooks, `docs/gui-contract.md` rewrite | Remove Rust/Flutter/proto edge; old-wire artifacts/tests; optional guarded legacy ingress | Full gate including desktop/packaging checks |

Slice 3 ordering inside the edit set: (a) add presenter/plugin + client wiring in `PlatformComposition`/`Program.cs`; (b) switch `LauncherHost` daemon branch to `RunDaemon` and delete `DaemonComposition`/`LegacyDaemonWireHost`; (c) remove old CLI adapter/component hooks and delete old stack files; (d) update/delete tests; (e) add guards/migration tests. The repository only needs to compile/green at the slice boundary (Slice 3 is one logic change).

### 5.2 Test matrix (new `tests/Re.Daemon.Tests` + updated CLI/Application tests)

| Requirement | Test file/case |
|---|---|
| Protocol codec, golden header, every call/reply/event/control/result roundtrip, unknown discriminator mapping, limits | `Protocol/FrameCodecTests.cs`; `Protocol/DtoRoundTripTests.cs` (all 60 calls + 5 control + 17 result values) |
| Frame limits/malformed/truncation/oversize/trailing bytes/unknown flags/kind | `Protocol/MalformedFrameTests.cs` (boundary sizes 64 KiB/1 MiB/8 MiB, truncated header/body, invalid JSON, oversized length rejected before allocation via test stream that fails on read) |
| AOT/trimming/no stringified JSON | `Protocol/AotGuardTests.cs` + `tools/Re.Daemon.AotProbe` publish; source scan for `JsonElement`/`*Json`/argv/old names |
| Handshake mismatch matrix, token auth, constant-time auth, no token leakage, capabilities/minor negotiation, catalog mismatch | `HandshakeTests.cs` (wireVersion, api major/minor, module contract, capability, token wrong/missing, expected catalog diff, timeout, hello oversize, pre-typed old daemon bytes → `daemon.restart-required`) |
| Endpoint parity Linux/Windows simulation, token/endpoint/pid/lock files, perms, atomic replace/delete-if-owned, stale socket, pid identity, startup lock loser doesn't touch ledger | `EndpointTests.cs` (uses `DaemonEndpointPaths.Resolve` both `windows:true/false`, real Unix socket + loopback listener injection; assert 0700/0600 Unix; lock contention; stale socket delete-once; pid reuse refused) |
| Real socket roundtrip **every** `IApplicationApi` method | `Server/ApplicationApiRoundTripTests.cs`: fixture `LauncherRuntime` with fake game/module services; each query/plan/single-step call; all 18 starts (idempotent duplicate returns `AlreadyRunning`, id-conflict on changed fingerprint/result contract); `WatchOperation` replay/tail/terminal/not-found/history-trim resync; `GetOperation`/outcome; paging + stale cursor; `WatchState` domain/catalog/resync/external-write; settings/trust reload; accounts; content; pack; deployment; update; overview/doctor; local identity; all control calls |
| Prompt/cancel/timeout/secret | `Server/PromptAndCancelTests.cs`: answer accepted, stale, not-found, invalid answer, finished; secret answer never in event/ledger/log; completion timeout/caller CT; cancel cleanup terminal; disconnect does not cancel; cancel after finish returns accepted=false |
| Concurrent clients, multiplexing, backpressure, gaps, large frames | `Server/ConcurrencyAndBackpressureTests.cs`: two watchers on one op; concurrent unary calls on one connection; >32 calls → overloaded error; >16 connections/streams; stalled watcher overflow → resync/stream error without blocking producer; large log/result rejection/truncation; sequence gap reopen; slow reader; connection close resets streams |
| Client proxy, reconnect/replay/resync, autostart once, error mapping | `Client/DaemonClientTests.cs`: real server + client for API families; kill/restart server (same endpoint, new epoch) → state watch epoch resync, op watch replay/sealed outcome, read retry, start retry same idempotency no duplicate; domain error vs transport error codes; fake `IDaemonProcessLauncher` single spawn per lifecycle; no per-operation spawn |
| Single-instance/stale socket/pid/stop fallback, stop/drain/reload/upgrade | `Server/LifecycleTests.cs`: second `daemon run` exits 1 without ledger writes; stale socket replaced; stop waits grace/cancel active; stop leaves in-flight rows sealed next start; drain refuses starts (`daemon.busy` with ids) while queries work; cancel drain; reload keeps connection/old gen until lease ends; reload failure keeps old gen; trust reload rollback; upgrade control flow (`ProductUpdateService` with fake control) |
| Recovery/durable sealing/kernel recovery/legacy migration/scheduled op | `Server/RecoveryTests.cs`: in-flight typed row sealed `RecoveryRequired` with kernel recovery summary; legacy `re.daemon/operation` in-flight migrated/sealed, `re.daemon/command-history` discarded; scheduled update appears via `QueryOperations`/`WatchOperation`/`Cancel` and doesn't duplicate across restart |
| No child `rl` spawn / no argv RPC | `GuardsTests.cs` + `scripts/check-architecture.sh`: source scan `Re.Daemon`/`Re.Application`/host daemon paths for `Process.Start`/`CommandProcess`/`CommandSessionHost`; runtime test with path shim/process list asserting no child during operations; protocol source scan for `Argv`/`RunCommand`/`StartCommand`/old `DaemonFrame` |
| CLI presenter tests | `tests/Re.Cli.Tests/DaemonPresenterTests.cs` (rewrite `DaemonStatusPayloadTests.cs`): fake `IApplicationApi` + `IDaemonControl`; not-running status payload; skew/version; start/stop results; ops list paging/empty; attach detached/follow/not-found; cancel accepted/code; `ProductUpdateService` idle/busy/restart-required (update `UpdateTests.cs`) |
| First-page latency / no-spawn | `Server/FirstPageLatencyTests.cs`: warm handshake + `GetOverview` p95 ≤ 50 ms over real Unix socket with fixture generation; assert no child process spawned (`Process.GetProcesses` snapshot/guard seam) |
| Public API/AOT/publish | Build with `TreatWarningsAsErrors`; `Re.Daemon.Protocol`/`Client` AOT probe publish; `scripts/package-cli.sh` layout invariant (9 entries unchanged); `PublicApi.Re.Product.txt`/`Re.Application.txt` deliberate update if codes/accessors added |

### 5.3 What must change in Cut 2/host/API now to unblock (owners)

1. **`Re.LauncherHost.csproj`:** add `<InternalsVisibleTo Include="Re.Daemon" />` and `Re.Daemon.Tests` (plus `rl` already there). **`Re.Application.csproj`:** add `InternalsVisibleTo Re.Daemon` for `ApiErrorMapper` (or make `Map` public deliberately). **`Re.Product.csproj`:** no new refs.
2. **`LauncherHostOptions`/`LauncherHost`:** add `RunDaemon` callback and make daemon branch call it; delete `DaemonComposition.RunAsync` use. This is required for `Re.LauncherHost` to remain daemon-unaware.
3. **`LauncherRuntime`/`GenerationManager`/`HostGeneration` (S4Cut2Fix):**
   - Expose internal accessors `DaemonEpoch`, `Core`, `Generations`, `OperationStore`, `Time` (already internal; ensure visible to `Re.Daemon`).
   - **Lease every API call**, not only operation-returning ones (review blocker 6): `LeasedApplicationApi` should lease all generation API member calls (queries/plans/settings/doctor/search/etc.) for the duration of the call; `WatchStateAsync` routed to core state avoids generation lifetime issues. Add a helper if server needs a single `RunWithLeaseAsync`.
   - **Recovery order/kernel recovery** (blocker 3): run kernel `KernelSession.RecoverAsync` once under daemon startup lock for typed in-flight rows as well as legacy; fold summary into sealed operation diagnostics; run recovery before loading the initial generation (or expose a two-phase `LauncherRuntime` construction that creates core with a persisted/bootstrap catalog identity, recovers, then prepares/attaches initial generation). At minimum expose a hook so `DaemonProcess` can run kernel recovery + legacy migration before `LauncherRuntime.CreateAsync` seals rows.
   - **Bounded shutdown** (blocker 9): add `GenerationManager.ShutdownAsync(TimeSpan grace, bool cancelActive, CancellationToken)` / `LauncherRuntime.DisposeAsync(TimeSpan?)` that stops scheduler, retires current, cooperatively cancels active operations when requested, and waits up to the deadline without blocking forever on active leases (leave surviving operations for crash recovery); `DaemonProcess` must be able to exit while prompts/long ops still hold leases. Also ensure `DrainAsync` does not hold `_switchGate` for the entire wait duration (blocks reload/dispose); use a separate drain gate/loop.
   - Fix `HostGeneration.StartOperationAsync` mapping `Canceled` outcome to `Failure` (additional gap) and trust/reload/dispose/activation-leak blockers 1/7/8.
   - Expose effective core limits (`MaxEventHistory`, `MaxRetainedOperations`) or construct `ApplicationCore` with `DaemonLimits` values (512/256) so `HelloResponse` truthful.
4. **`Re.Application` coordinator/API:**
   - Add non-generic outcome wait/read: `Task<OperationRecord?> GetOperationOutcomeRecordAsync(string operationId, CancellationToken ct)` (waits while live, returns record with canonical `ResultPayload`, contract, status, error, diagnostics) so `Re.Daemon` can answer `GetOperationOutcomeCall` without `T`.
   - Enforce `MaxLogLineUtf8Bytes = 16 KiB` in `OperationCoordinator.Log` (truncate or reject) and `MaxTerminalResultBytes = 1 MiB` in `OperationResultContracts.TrySerialize`/`CompleteAsync` (typed `operation.result-unserializable`), and keep sequence/journal behavior durable.
   - Move `HostGeneration.AcquireLease`'s literal `"daemon.busy"` to `ApiErrorCodes.DaemonBusy`; add `ModuleContractMismatch` code.
   - `OperationSummary`/`OperationFinishedEvent` already carry result contract; no duplicate wire types.
5. **`Re.Platform.Local/ProductPaths.cs`:** add `DaemonEndpointInfo` using `DaemonEndpointPaths` and make `DaemonSocket`/`DaemonPid`/`DaemonToken`/`DaemonLock` delegate; align portable-root and `XDG_RUNTIME_DIR` runtime root (`<root>/run/rook`, `$XDG_RUNTIME_DIR/rook`) and update affected tests/read models.
6. **`Re.LauncherHost/OperationStoreHostPlugin.cs`/`HostRuntime.EnsureDaemonHostAsync`:** keep only new operation components; move legacy migration registration into `Re.Daemon/Legacy` (added by `DaemonProcess` before `EnsureDaemonHostAsync`), so Cut 3 deletes legacy records from host.
7. **`Re.LauncherHost/LauncherComposition.cs`/`ActiveComposition.cs`:** remove `DaemonGateway` construction/property; let `Re.Cli.App/PlatformComposition` construct the typed client/control (host stays daemon-transport-free). Add active-generation `ApplicationRuntime.Create(...)` ephemeral API if CLI plugins consume `IApplicationApi`.
8. **`Re.Cli.App/ProductUpdateService.cs`:** change constructor to typed `IDaemonControl` (or adapters in PlatformComposition) and update `UpdateTests`/`PlatformComposition`; `RestartDaemonIfIdleAsync` must use drain/stop/start and report restart-required for old daemons.
9. **Placement/scheduler blockers 10/11:** typed API starts and scheduler must route module work through `ModuleOperationDispatcher` with fail-closed ownership and EffectPlanner/policy metadata before the typed daemon exposes them; otherwise Cut 3 exposes a fail-open daemon. S4Cut2Fix owns; gate Slice 2/3 until fixed.
10. **Project/test wiring:** add `Re.Daemon.Protocol`, `Re.Daemon`, `Re.Daemon.Client`, `tests/Re.Daemon.Tests` to `rook.slnx`; add test project to `gate.sh` test list; regenerate `tests/test-baseline.txt` via `scripts/update-test-baseline.sh`; update `tests/Re.Module.Sdk.Tests/PublicApi.Re.Product.txt` if `ApiErrorCodes` additions land (deliberate ABI change).

### 5.4 Risks and mitigations

- **Cut 2 host blockers still open** (trust rollback identity, leases on queries, recovery order/kernel recovery, bounded shutdown, reload/dispose race, activation leak, placement, scheduler consent): server control/reload/stop and typed operations cannot be trustworthy until they land; Slice 0 is mandatory and gated before Slice 3.
- **Legacy `rookd`/Flutter breakage:** deleting old wire in Cut 3 while `apps/desktop` and `daemon/` Rust remain makes desktop backend unusable; land Cut 4 in the same release train (recommended) or use guarded legacy ingress on a distinct path; never sniff protocols.
- **Endpoint drift/pre-S4 daemon:** `ProductPaths` vs `DaemonEndpointPaths` mismatches and old `.startup` lock; probe old endpoint/pid before recovery; `rl daemon status` must diagnose `daemon.restart-required` without parsing old JSON; `rl daemon stop` falls back to verified pid signal.
- **`ApiException` sealed / public API baselines:** avoid subclassing; every Product API change updates `PublicApi.*.txt` deliberately.
- **AOT/trimming:** only source-gen `JsonTypeInfo`; explicit `[JsonSerializable]` roots; AOT probe publish in gate; `rl` single-file publish bundles new managed DLLs inside `rl` (no layout change, no new native libs).
- **Backpressure/stream correctness:** bounded queues with explicit stream error/resync, never block operation producer; sequence-gap reopen; client and server queue tests.
- **Secret leakage:** token never logged; prompt answers never persisted/evented/echoed; redaction at coordinator plus protocol guard tests; token file mode 0600/dir 0700 test; Windows endpoint record private.
- **Durable legacy rows:** one-way migration idempotent by `"legacy:" + id`, never reconstructs argv command sessions; crash mid-migration leaves row for retry.
- **`Re.LauncherHost` still transitively references `Re.Cli`:** keep daemon path free of CLI types/usages; guards scan source/compiled references; full removal belongs to S7.
- **Performance:** first-page latency measured on real Unix socket with warm generation and no process spawn; avoid unbounded frame allocations (header length check before allocation; stream queues bounded); writer batching/flush policy avoids per-event syscall overhead where possible.

**Verification note:** This blueprint was produced without running `dotnet`/builds/tests; the verification gates listed above (Slice gates, full `gate.sh --app-only`, AOT probe, `scripts/check-architecture.sh`) are the checks the implementing