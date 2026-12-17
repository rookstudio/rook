# S4 Design Report — Daemon In-Process Execution, Typed C# Transport, Ledger Bridge, and Edge Retirement

Read-only design. No files were modified and no builds/tests were run.

---

## 1. Executive decisions

1. **One operation runtime, owned by `Re.Application`, hosted by the daemon process.**  
   The daemon’s process-scoped `ApplicationCore` owns one durable `OperationCoordinator` (ledger, idempotency, event sequence, prompts, cancel, replay), one `StateHub`, and one `EffectPlanner` lock. Module/service graphs and `ApplicationApi` implementations are generation-scoped and lease the generation while operations run. The old `OperationSessionHost` / `OperationEventHub` / `CommandSessionHost` / separate command-history ledger are deleted, not wired beside the new coordinator.

2. **New framed typed C# protocol, not an evolution of the old JSON-lines daemon protocol.**  
   The old newline-JSON shape is one-request-per-connection, flat nullable `DaemonFrame`s, argv RPCs, stringified `payload_json`/`data_json`, no multiplexing, no modern handshake/capability negotiation, and no real auth on Unix. `Re.Daemon.Protocol` defines a length-prefixed frame (binary 16-byte header + source-generated UTF-8 JSON typed body), one multiplexed authenticated local connection, typed call/reply/event unions, bounded replay/streaming, and no `JsonElement`/stringified payload boundary for first-party results.

3. **`Re.LauncherHost` is the only composition root, but does not reference `Re.Daemon`.**  
   `Re.LauncherHost` provides a daemon-neutral `LauncherRuntime` and `HostGeneration` factory (services, `IApplicationApi`, module registry, placement map, generation lease, reload disposal). `Re.Daemon` references `Re.LauncherHost` and `Re.Daemon.Protocol`; `Re.Daemon.Client` references `Re.Daemon.Protocol` and `Re.Product` only; `rl` (`Re.Cli.App`) wires the daemon entry point into `LauncherHostOptions`.

4. **Truly one truth for operations.**  
   An operation record is created durably before work starts; events receive monotonic sequence numbers in the host; terminal state/result/diagnostics and the terminal event are committed atomically; pending prompts, cancellation tokens, and live subscribers are host-local in memory. A daemon crash seals in-flight operations as `RecoveryRequired` on next start; it never replays work automatically. Disconnect never cancels work; only explicit cancel does.

5. **CLI stays argv/in-process; desktop/Avalonia uses typed API.**  
   One-shot CLI commands use the same `IApplicationApi` implementation in-process with an ephemeral operation store. CLI daemon commands (`daemon status|start|stop`, `ops list`, `attach`, `daemon cancel`) become presenters over `Re.Daemon.Client` control/operations APIs. No CLI child process is spawned per operation. `--background` submits a typed operation to the daemon instead of `SubmitCommandAsync(argv)`.

6. **Rust `rookd`, gRPC/proto, and old argv RPCs are not wrapped or reimplemented.**  
   The new protocol never carries `RunCommand`/`StartCommand` or argv. `daemon/`, `protocol/rook/v1/launcher.proto`, Dart proto/gateway, old C# command frames/session host, and legacy packaging/gate hooks are deleted in the train that removes Flutter. The only permitted transition is a frozen legacy listener on the old endpoint during the transition window, sharing the same coordinator/ledger, with an explicit removal condition (see §8–§9). If a zero-shim landing is required, land the old-wire deletion and Flutter cutover in the same release train.

---

## 2. Current code map (what S4 replaces)

### 2.1 Host and daemon entry

| File | Current behavior | S4 impact |
|---|---|---|
| `src/Re.LauncherHost/LauncherHost.cs:12-138` | Bootstrap/global scan, passive read shortcut, opens store, creates `HostRuntime`, routes `daemon run` via `DaemonInvocation`, otherwise active CLI. | Keep thin bootstrap; split `HostRuntime` creation into process scope vs active CLI plugin; call a daemon callback supplied by `rl` (`LauncherHostOptions`) instead of importing daemon composition. |
| `src/Re.LauncherHost/HostRuntime.cs:29-220` | Per-process store/jobs/vault/HTTP/launch/play/module services; always creates `DaemonGateway` (`:164-172`), `ReCliPlugin`, and terminal/json prompt/progress; `CreateModuleServices` at `:328-435`; scheduled updates loop at `:515-562`. | Daemon runtime must not create `DaemonGateway` or `ReCliPlugin`; move scheduled updates into a typed daemon scheduler; prompt/progress bridge must be per operation (AsyncLocal/host bridge), not generation-global stderr. |
| `src/Re.LauncherHost/DaemonComposition.cs:24-220,237-428` | Composes a daemon host, creates `StoreOperationLedger`, `OperationEventHub`, `OperationSessionHost`, `CommandSessionHost.WithLedger`, runs `DaemonRecovery`, loads module generation via `DaemonModuleHost`, runs `DaemonServer` loop and reloads by restarting the listener. | Replace with `DaemonProcess` + `GenerationManager`: one listener for process lifetime, one durable coordinator, generation lease/reload without closing the socket. `ResolveSubmit`/`AddDaemonHandler` path is obsolete after S4. |
| `src/Re.LauncherHost/DaemonModuleHost.cs:8-83` | Holds current generation; `ReloadAsync` loads next, swaps, then immediately releases previous. | Delete/replace with generation manager holding old generations while `GenerationLease` / active operation references exist. Do not unload modules under running work. |
| `src/Re.LauncherHost/ActiveComposition.cs:194-303` | CLI active composition; isolated invocation uses `Process.Start` to re-enter `rl` worker (`CreateIsolatedInvoker`). | Daemon path must never use this; isolated operations go through `Re.Host/Sandbox` broker + `Re.Sandbox.Worker`. Keep CLI path until S5/S6 removes `ModuleExecution.Isolated`. |
| `src/Re.LauncherHost/ProcessDaemonLauncher.cs:13-130` | Detached re-entry of `rl daemon run` via `setsid`/`nohup` or `cmd.exe`. | Move/share as `DaemonProcessLauncher` for `daemon start`/desktop autostart; one spawn per daemon lifecycle, never per operation. |
| `src/Re.LauncherHost/LauncherHostOptions.cs:5-25` | Platform plugin callback; no daemon entry callback. | Add daemon entry callback and daemon-specific options; `Re.LauncherHost` remains unaware of `Re.Daemon`. |

### 2.2 W2 application API (process-scoped island)

- `src/Re.Application/Api/ApplicationRuntime.cs:31-150` creates one `StateHub`, one `OperationCoordinator`, one `EffectPlanner` per runtime; currently has **zero production call sites** outside `Re.Application` itself.
- `src/Re.Application/Api/OperationCoordinator.cs:122-235,270-430,450-727` is process-scoped and owns its own `_entries`, `History`, prompts, subscribers, retention. It serializes terminal values into `JsonElement` (`SerializeValue`, `:332-340`). It does not use any durable store.
- `src/Re.Application/Api/StateHub.cs:1-254` has revision/history/resync, but cursor identity has only `CatalogGeneration` + `Revision`; no daemon boot epoch, so a daemon restart resetting revision can look like a valid cursor.
- `src/Re.Application/Api/EffectPlanner.cs:15-120,223-383` has plan hashing, consent validation, paging/error mapping; planner lock is per `ApplicationRuntime`, so separate generations would not serialize re-planning unless moved to one process core.
- `src/Re.Application/Api/ContentApi.cs`, `GamesApi.cs`, `AccountsApi.cs`, `SettingsApi.cs` start operations with `EffectPlanner.OperationId(kind, fingerprint)` and per-call in-memory fingerprints. `SettingsApi.cs:42-65` changes trust mode by synthesizing a new catalog generation in memory, without actually reloading modules.
- Product contracts: `src/Re.Product/Api/ApplicationApiContracts.cs` (version major/minor, `ApiErrorCodes`, `PageRequest`/`StateCursor`, `ApiError`/`ApiDiagnostic`, `Effect`/`ConsentGrant`/`EffectPlanView`, `OperationHandle<T>`), `AccountsOperationsSettingsContracts.cs:83-310` (`OperationSummary`, `OperationEvent`/`OperationFinishedEvent` with `JsonElement? Value`, prompts, `StateEvent`, `IOperationsApi`, `IApplicationApi`), `ApplicationApiJsonContext.cs` (source-generated JSON metadata). `Re.Product` is internal and may change in S4; `Re.Module.Contracts` is public contract 4 and may not.

### 2.3 Old daemon stack and CLI wrappers

| Piece | Current files | S4 action |
|---|---|---|
| Old JSON-lines protocol/types | `src/Re.Application/Operations/DaemonProtocol.cs:1-161`; `src/Re.Module.Contracts/Application/DaemonContracts.cs:1-45` (`DaemonRequest`, argv fields); `SubmitContracts.cs:1-26` | Delete old `DaemonProtocol.cs`; freeze public contract-4 `DaemonRequest`/`SubmitContracts` until S5 contract-5 atomic cut, never use them in new daemon. |
| Old server/client | `DaemonServer.cs`, `DaemonClient.cs`, `DaemonGateway.cs`, `DaemonEndpoint.cs`, `DaemonStartupLock.cs`, `DaemonPidFile.cs` | Replace with `Re.Daemon`/`Re.Daemon.Client`; retain verified pid-file mechanism under new endpoint/lifecycle code. Delete old server/gateway/client files. |
| Old ledger/session/event | `OperationLedger.cs`, `OperationSessionHost.cs`, `OperationSession.cs`, `OperationEventHub.cs`, `DaemonRecovery.cs`, `CommandHistory.cs`, `CommandSessionHost.cs` | Delete; new coordinator owns durable ledger + replay + recovery. No second ledger. |
| CLI daemon commands | `src/Re.Cli.App/DaemonProductPlugin.cs:17-362`, `src/Re.Cli/Commands/Product/DaemonCommands.cs:1-110`, `Re.LauncherHost/DaemonCommandHistory.cs`, `DaemonBackground.cs` | Rewrite commands as presenters over `Re.Daemon.Client`; delete argv wrappers, probe, old command history, background argv submit. |
| Update integration | `src/Re.Cli.App/ProductUpdateService.cs:81-95,634-680`; `PlatformComposition.cs:17-92` | Replace `DaemonGateway.StatusAsync/ActiveOperationsAsync/RestartAsync` with typed control client status/drain/restart; stop registering daemon host components through CLI plugin. |
| Daemon old entry | `DaemonInvocation.cs`, `DaemonComposition.RunAsync`, `ProcessDaemonLauncher` | Retain `daemon run` recognition, wire to `Re.Daemon` from `rl`; keep endpoints shared. |

### 2.4 Rust/proto/Flutter edge

- `daemon/src/main.rs:1-243` gRPC `LauncherService` (`Hello`, `RunCommand`, `StartCommand`, `AnswerPrompt`, `ListOperations`, `CancelOperation`, `WatchEvents`), `daemon/src/backend.rs:1-263` newline-JSON client to C# daemon, `rook_launcher.rs` Windows launcher.
- `protocol/rook/v1/launcher.proto:1-197` contains argv RPCs and stringified `payload_json`/`data_json`.
- `apps/desktop/lib/src/backend/grpc_launcher_gateway.dart:1-230` and `launcher_gateway.dart` call `RunCommand`/`StartCommand` with argv; `grpc_launcher_gateway.dart` also has its own token/endpoint search order that differs from C# `ProductPaths`.
- `src/Re.Platform.Local/ProductPaths.cs:111-139,170-250`: Windows endpoint is `%LOCALAPPDATA%\rook\run\daemon.endpoint`, runtime root under `%LOCALAPPDATA%\rook\run`; docs/Rust README/Dart token lookup disagree or say `%APPDATA%`. Fix with one shared endpoint resolver.

### 2.5 Sandbox placement

- `src/Re.Host/Sandbox/SandboxBroker.cs`, `SandboxBrokerSession.cs`, `SandboxRefusals.cs`; `src/Re.Platform.Local/Sandbox/SandboxExecutor.cs`, `SandboxWorkerBridge.cs`, `SandboxWorkerSession.cs`; `src/Re.Sandbox.Worker/Program.cs` are the intended guest worker/broker seam. Worker admission is currently closed and must remain fail-closed. Old daemon path has no placement gate; old active CLI path still has a self-hosted `rl` worker spawn.

---

## 3. Target assembly and runtime ownership

### 3.1 Projects and dependencies

| Project | References | Owns |
|---|---|---|
| `Re.Product` (changed) | Module.Contracts, core contracts | Shared typed API contracts, `DaemonEndpointPaths` pure resolver, canonical errors/diagnostics/events/prompts/consent, source-generated JSON context. No CLI/Host/Application/Daemon references. |
| `Re.Application` (changed) | Product, Module.Contracts, Host/Kernel/Accounts | `ApplicationCore` (shared `StateHub`, `EffectPlanner`, durable `OperationCoordinator`), `ApplicationApi` implementations per generation, `IOperationStore`/store implementation, error mapper, state publication. No transport/CLI/daemon references. |
| `Re.LauncherHost` (changed) | Application, Host, Kernel, Modules, Platform.Local, Product, Modules etc.; **no `Re.Daemon`** | `LauncherRuntime` process services, `HostGeneration`/`LauncherGenerationFactory`, module loading, catalog publication, placement map, `ApplicationCore` construction, generation leases/disposal. |
| `Re.Daemon.Protocol` (new) | **only `Re.Product` + BCL** | Frame header/codec, typed call/reply/event DTOs, handshake, capabilities, error codes, endpoint record, limits/constants, source-gen `DaemonProtocolJsonContext`. No server/client/host/application logic. |
| `Re.Daemon` (new) | `Re.Daemon.Protocol`, `Re.LauncherHost`, `Re.Application`, `Re.Product`, Host sandbox seam | Process lifecycle, listener, connection/session, auth, handshake, generation manager/reload leases, scheduled-update host, control calls, recovery, optional frozen legacy ingress. |
| `Re.Daemon.Client` (new) | `Re.Daemon.Protocol`, `Re.Product` only | `DaemonClient : IApplicationApi` proxy, operation watch/prompt/cancel/state resubscription, reconnection, `IDaemonControl`, process autostart abstraction. No server/host/Application reference. |
| `Re.Cli.App` (`rl`) | LauncherHost, Daemon, Daemon.Client, Cli, Cli.UiKit | Thin entrypoint; wires `Re.Daemon` entry callback into `LauncherHostOptions`; platform CLI plugin registration. |
| `Re.Cli` | Cli.UiKit, Product, Application (currently; target thin) | Argv descriptors and presenters; daemon CLI commands call typed client/control. |
| Desktop `Rook.Desktop.Core` (S6) | `Re.Product`, `Re.Daemon.Client` | View models/services, prompt/consent coordinator, reconnect/resync, pagination/cache. No Flutter/proto/argv. |

`Re.Daemon` referencing `Re.LauncherHost` is allowed; `Re.LauncherHost` must not reference `Re.Daemon` or `Re.Cli.UiKit`. Keep `Re.LauncherHost` transitions isolated: remove `ReCliPlugin` and `DaemonGateway` creation from the daemon runtime path in S4 rather than adding more daemon hooks to `HostRuntime`.

### 3.2 Process-scoped vs generation-scoped

```
DaemonProcess (process lifetime)
 ├─ Endpoint listener(s), connection sessions, codec, auth
 ├─ ProductStore / KernelWorkspace / LocalProcessSessions (durable)
 ├─ ApplicationCore (process lifetime)
 │   ├─ StateHub (catalog identity, revision, event history, resync)
 │   ├─ EffectPlanner (one cross-generation re-plan/consent lock)
 │   └─ OperationCoordinator (one durable ledger, replay, prompts, cancel, idempotency)
 ├─ GenerationManager
 │   ├─ current HostGeneration ── ApplicationApi (queries/commands/plan/start) ── PluginHost/ModuleServices
 │   ├─ draining HostGenerations (kept alive by GenerationLease)
 │   └─ DaemonOperationScheduler
 └─ DaemonControl (status, stop, drain, reload, client counts)
```

- `ApplicationCore` is created once per daemon process. `ApplicationApi` is built per generation from its `ApplicationApiDependencies` plus the shared core. Operations started by a generation capture that generation’s `GenerationLease` and service closures.
- CLI one-shot creates `ApplicationCore` with `InMemoryOperationStore` (process-scoped) and a single `HostGeneration`; it never writes daemon ledger rows.
- Daemon creates `ApplicationCore` with `StoreOperationStore` over the product store; all daemon operations and scheduled work use that one coordinator.
- `StateHub` and `EffectPlanner` are shared across generations so old draining operations and new-generation operations serialize re-planning and publish one coherent state stream.

---

## 4. Daemon lifecycle, endpoints, auth, upgrades

### 4.1 Startup / autostart / single instance

1. `rl daemon run` (hidden self-invocation via `DaemonInvocation`) reaches `LauncherHost`, which has created the process-scoped runtime (paths/store/workspace/HTTP/process sessions) and calls the daemon callback supplied by `rl`.
2. `DaemonProcess` acquires the single-instance startup lease **before** opening recovery or serving:
   - Unix: exclusive `FileStream`/`flock` at `<endpoint>.lock` (as `DaemonStartupLock` does), private runtime directory `0700`.
   - Windows: exclusive file lock under `%LOCALAPPDATA%\rook\run` beside endpoint record; file-handle lock is async-safe.
   - Existing `DaemonPidFile` identity (pid + process start time + optional uid) is reused for verified stop fallback.
3. Run kernel/module delivery recovery once under the lease; create `ApplicationCore`; load recovery rows and seal interrupted operations as `RecoveryRequired`; run one kernel `KernelSession.RecoverAsync` and fold its summary into recovery diagnostics. Do not run recovery from a losing second process.
4. Load the initial `HostGeneration` fully (modules, trust/revocations, plugin activation, catalog projection) **before** advertising an endpoint or answering handshake. Publish catalog/read models only after the generation is complete; if publication/load fails, fail startup cleanly rather than serving half a generation.
5. Bind/listen and publish endpoint identity atomically; write `daemon.pid`; start accepting. `Hello` is served only after this point.
6. `DaemonProcessLauncher` (moved/shared into `Re.Daemon.Client` or a small launcher helper used by both CLI and desktop) starts `rl daemon run` detached once when asked (`rl daemon start`, desktop autostart, `--background` if enabled): `setsid`/`nohup` on Unix, detached `CreateProcess`/`cmd` without a console window on Windows; passes `--profile`/`--root` exactly once; logs to private runtime log. The client serializes concurrent autostarts with a single-flight lock and polls endpoint + handshake for a bounded timeout (10 s). Spawning is per daemon lifecycle, never per operation.
7. A daemon that is already listening is never replaced. A second `daemon run` exits 1 with the existing single-instance refusal before touching the ledger.

### 4.2 Endpoint and auth rules (one implementation)

Put pure path resolution in `src/Re.Product/DaemonEndpointPaths.cs` (no I/O), used by `ProductPaths.DaemonSocket` and `Re.Daemon.Client`/server. Delete duplicate path/token walking in Rust/Dart/scripts.

- **Precedence:** explicit profile/portable root (`--profile`, `--root`, `RL_PROFILE`, `RL_PORTABLE_ROOT`) selects `<root>/run/rook/...` and ignores ambient `ROOK_RL_DAEMON_SOCKET`; otherwise `ROOK_RL_DAEMON_SOCKET` override; otherwise:
  - Linux/macOS: `$XDG_RUNTIME_DIR/rook/daemon.sock` if set, else `$XDG_DATA_HOME/rook/run/daemon.sock`, else `$HOME/.local/share/rook/run/daemon.sock` (keep actual socket + token + pid + lock in that per-root directory).
  - Windows: `%LOCALAPPDATA%\rook\run\daemon.endpoint`; never `%APPDATA%`. The endpoint JSON is `{ "port": <ephemeral>, "token": "<64 hex>", "wireVersion": 1 }`, written atomically with private ACL/0600 equivalent. Bind only `IPAddress.Loopback`, port 0.
- **Auth:** one per-run 256-bit token, generated at start, written privily (`daemon.token` mode 0600 on Unix; embedded in `daemon.endpoint` on Windows; parent directory 0700/user-only). Every connection sends it in `HelloRequest`; server validates in constant time before dispatching any call. Unix additionally checks peer uid where available (`SO_PEERCRED` Linux / `getpeereid` macOS) and keeps socket 0600 in a 0700 directory. Token rotates each daemon start; old connections fail after restart. Never log the token.
- **Endpoint record:** shared record DTO in `Re.Daemon.Protocol`; atomic write/delete-only-if-owned behavior moved from old `DaemonEndpoint.cs`; no `%APPDATA%`/`ROOKD_TOKEN_FILE`/`rookd.pid` variants remain.

### 4.3 Shutdown, crash, detached work

- **Stop:** typed control `Stop(GraceSeconds, CancelActive)`. Immediately stop accepting new connections/new operation starts; reply to in-flight calls with `daemon.shutting-down`. Wait up to grace for active operations to reach terminal if `CancelActive=false`; otherwise cancel cooperatively, bounded wait, then exit. Operations not terminal are left as durable in-flight rows and will be sealed `RecoveryRequired` next start. Detached game sessions remain tracked by the durable process-session store and survive; no daemon shutdown kills them.
- **Crash:** next start sees in-flight operation rows. It runs kernel recovery once, marks each interrupted operation `RecoveryRequired` with a terminal `OperationFinishedEvent` and `ApiError` code `operation.interrupted`, expires pending prompts (answers become `operation.finished`/`prompt.stale`), removes in-flight rows after writing terminal history. Do not restart work. Detached sessions are recovered from their existing store; terminal operation history remains durable for bounded retention.
- **Drain for update:** `DrainForUpdate(Timeout)` refuses new operation starts but serves queries/watch; returns `daemon.busy` with active operation ids if not idle. It never cancels. The daemon exits only when idle.

### 4.4 Reload / drain / catalog swap

- `Reload` is a typed control call on the process listener; the listener stays open and clients stay connected.
- Build the next `HostGeneration` completely (module load/trust/revocation/catalog descriptors/plugin activation) while the current generation serves. Publish catalog/read models only after success.
- Under a generation switch lock, replace the current generation pointer and publish `CatalogChangedEvent` through the one `StateHub` (new generation/digest/trust/contract/changed modules), bumping state revision. New requests bind to the new generation. If load/publication fails, the old generation remains current and the control call returns a typed `catalog.reload-failed` error.
- Existing operations retain a `GenerationLease` on the old generation; old generation is deactivated and disposed only when its lease count reaches zero. Do not apply the old 30 s timeout that swaps then releases the old host while module work may still run.
- Old plans/cursors carry the old catalog generation/digest and state revision; they are refused with `consent.plan-mismatch`/`query.stale-cursor`, and clients receive `CatalogChangedEvent` plus snapshots for the new generation.
- Trust-mode setting change: do not synthesize a catalog generation inside `SettingsApi.SetSettingAsync` as today. Daemon-side setting change of `trust.mode` must request a generation reload under the switch lock and only advertise the new trust/catalog identity after the reload succeeds; rollback/refuse the setting on load failure. CLI in-process can keep local behavior until its own reload path exists.

### 4.5 Scheduled updates

- Delete `HostRuntime.RunScheduledUpdatesAsync` directly calling `ContentUpdateWorkflow.RunDueAsync(confirmed: true)` outside the ledger (`HostRuntime.cs:515-562`).
- `DaemonOperationScheduler` submits each due update as a normal coordinator operation with kind `scheduled.content-update`, title, catalog/generation binding, and idempotency key derived from `(game, policy revision, due window)` so restart/retry does not duplicate. Store the durable policy revision in the request fingerprint. The stored policy is the durable consent basis; represent it explicitly in the operation/plan metadata rather than bypassing `EffectPlanner`.
- Skip starting a new operation if a live operation exists for the same game/policy kind; expose scheduled operations through normal `QueryOperations`/`WatchOperation`/`Cancel` and state events. Stop the scheduler before releasing a generation; it runs on the current generation's services and is recreated on reload.

### 4.6 Binary upgrades and version skew

- `ProductUpdateService` uses `Re.Daemon.Client`’s typed `IDaemonControl` instead of `DaemonGateway`: status/version, active count, `DrainForUpdate`, then stop/restart if idle. Never kill a daemon with active operations; return `busy`/`restart-required` instead.
- A running daemon cannot replace its own loaded binary/install tree. `rl update apply` / desktop updater performs staging and swap from the CLI/updater process: drain daemon, wait idle, stop, replace tree, start the new daemon if it was running. A scheduled/daemon-hosted check may stage/verify and report `restart-required`, not swap the running tree.
- Handshake version mismatch is a hard refusal (`daemon.incompatible` / `daemon.restart-required` naming versions). New clients never fall back to old JSON-lines. Upgrading from a pre-S4 daemon is done by the pre-S4 updater/installer stopping its old daemon before replacing the tree; otherwise an old daemon on the endpoint is diagnosed and instructed to restart, not spoken to by two protocols.

---

## 5. Transport: one typed C# protocol

### 5.1 Framing and codec

Use a new framed protocol in `src/Re.Daemon.Protocol` rather than evolving old `DaemonProtocol`:

```
16-byte header (little endian):
  magic[4]       = "RKD1"
  wireVersion[1] = 1
  frameKind[1]   = Hello | Call | Reply | Event | StreamControl | Error | Ping | Pong
  flags[1]       = 0 (reserved)
  reserved[1]    = 0
  correlationId[4] = uint32 (unary call id or stream id; 0 for hello/control unsolicited)
  payloadLength[4] = uint32 (body bytes, max enforced before allocation)

body: one typed JSON object chosen by frameKind, serialized with
      DaemonProtocolJsonContext (System.Text.Json source generation)
```

- **One serialization pass:** body is a typed closed union (`DaemonCall`, `DaemonReply`, `DaemonEvent`, `DaemonStreamControl`). No `payload_json`, `data_json`, base64 JSON, `JsonSerializer.Serialize(object, Type)`, or reflection lookup. Frame body is UTF-8 JSON; no newline framing, no character-count vs byte-count ambiguity, binary length check before allocation.
- **AOT/trimming:** every DTO and every reused `Re.Product` contract is registered in `DaemonProtocolJsonContext`; `JsonSerializerContext` `JsonTypeInfo` passed explicitly; add trim/AOT publish check. No dynamic `JsonDocument` parsing of business envelopes in production paths; protocol guard test forbids properties named `*Json`, `payloadJson`, `dataJson`, string payload/data and non-module `JsonElement` on wire DTOs.
- **Typed body tables:** one derived call per `IApplicationApi` method and one reply per result family. Examples: `GetOverviewCall` → `OverviewReply(OverviewSnapshot)`, `StartContentApplyCall(ContentApplyCommand, IdempotencyKey)` → `OperationStartedReply(OperationId, AlreadyRunning, OperationSummary)`, `WatchOperationCall(OperationId, AfterSequence)` → `StreamOpenedReply` + `OperationEvent` stream frames, `WatchStateCall(StateCursor, StateQuery)` → `StreamOpenedReply` + `StateEvent` stream frames, `CancelOperationCall` → `CancelReply(CancelResult)`, `AnswerPromptCall` → `PromptAnswerReply(PromptAnswerResult)`, control calls (`StatusCall`, `StopCall`, `ReloadCall`, `DrainCall`). Unknown call discriminator → `daemon.unsupported-method` without crashing.
- **Reuse contracts:** use `OperationEvent`, `OperationPrompt`, `PromptAnswer`, `StateEvent`, `ApiError`, `ApiDiagnostic`, `ConsentGrant`, `EffectPlanView`, `Page<T>`, `OperationSummary` from `Re.Product.Api` rather than duplicating protocol shadows. `Re.Daemon.Protocol` references only `Re.Product`.
- **Terminal result encoding:** replace the old `JsonElement? Value` wire/ledger path with an explicit `OperationResultContract` (stable contract id + optional schema digest) and typed result payload. First-party results serialize through the closed source-gen result types and deserialize directly to `OperationHandle<T>`’s `T`; generic module results use schema-validated inline `SchemaValue` data, not a JSON string. The coordinator stores the canonical result bytes once in the ledger; wire writes those typed value bytes inline; no parse-serialize round-trip on the typed path. Unknown result contract on replay yields a typed terminal diagnostic (`operation.result-unsupported`) rather than crashing/reinterpreting.

### 5.2 Handshake, versioning, capabilities

First frame on every connection is `HelloRequest`; server validates token and versions before any other frame:

```
HelloRequest:
  Token (string, per-run; never logged)
  WireVersion (=1), ApiMajor (=ApplicationApiVersion.Major), ApiMinor (=ApplicationApiVersion.Minor)
  ClientVersion, ClientId?, RequiredCapabilities?
  ModuleContractVersion (compiled expectation)
  ExpectedCatalogGeneration? / ExpectedCatalogDigest? / ExpectedTrustMode? (optional reconnect assertions)

HelloResponse:
  WireVersion, ApiMajor, ApiMinor, NegotiatedApiMinor (=min)
  DaemonVersion, DaemonPid, DaemonEpoch (fresh GUID per daemon process boot)
  ModuleContractVersion, CatalogGeneration, CatalogDigest, TrustMode, StateRevision
  Capabilities (Queries, Plans, Operations, Prompts, Cancel, StateWatch, DaemonControl, Reload, Drain, ModuleOperations)
  MaxFrameBytes, MaxEventHistory, OperationRetention
```

- Reject wire version mismatch (`daemon.protocol-mismatch`), API major mismatch (`daemon.api-incompatible`), module-contract mismatch (`module.contract-mismatch`), missing required capability (`daemon.capability-unsupported`), and auth failure (`daemon.unauthorized`) with a typed error frame/close; client refuses to proceed rather than guessing.
- Minor versions are additive: negotiate `min(clientMinor, serverMinor)`; capability flags cover optional additions. Removing/renaming a frame or field bumps API major.
- Catalog generation/digest/trust are initial identity, not a permanent refusal condition because reload changes them; clients observe `CatalogChangedEvent` and bind pages/plans to the new identity. If a reconnect supplies expected values and they differ, the server returns the current identity and the client enters resync (or refuses mutating calls until resynced) rather than silently using stale cached pages.
- `DaemonEpoch` is carried into `StateCursor`/snapshots so a daemon restart with reset `StateRevision` cannot alias an old cursor.

### 5.3 Calls, streams, prompts, cancel, replay, backpressure

- **Multiplexing:** one connection supports concurrent unary calls (bounded e.g. 32 in flight), operation watch streams, and state watch streams, distinguished by `correlationId`. Dedicated writer serializes frames; per-connection inbound/outbound queues are bounded.
- **Start/wait/tail:** `Start...Call` validates plan/consent synchronously, records the operation, returns `OperationStartedReply` with id/summary. Watch is a separate `WatchOperationCall(OperationId, AfterSequence)`; server replies opened, replays retained events `sequence > AfterSequence`, then tails live events, ending with the terminal `OperationFinishedEvent` plus `StreamEnd`. A client reconnect opens watch with its last received sequence; if history was trimmed, server sends `StreamError` with `ApiErrorCodes.OperationResyncRequired` + earliest/last sequence; client can query `GetOperation` summary/terminal and resync UI.
- **State stream:** `WatchStateCall(StateCursor, StateQuery)` returns snapshots via normal queries; server sends `DomainChangedEvent`, `CatalogChangedEvent`, or `ResyncRequiredEvent`. History is bounded; old cursor, catalog mismatch, or overflow produces `ResyncRequiredEvent` with current generation/revision. Coalesce repeated domain changes per domain/game/instance/target over a short window; never coalesce catalog/resync.
- **Prompts:** prompt events are sequence-numbered and durable within bounded history; prompts contain kind/id/default/options/labels/lines, with secret defaults stripped. Pending prompt continuation TCS is in memory on the operation. `AnswerPromptCall` validates operation id, prompt id, state (not finished, not already answered), prompt kind/bounds; stale/wrong prompts return `prompt.stale`, `prompt.not-found`, `prompt.invalid-answer`, `operation.finished`. Secret answers are delivered once to the waiting continuation and never written to events, logs, ledger, diagnostics or history.
- **Cancel:** explicit `CancelOperationCall`; cooperative cancellation token; cancellation cleanup runs; terminal state durable. Closing a connection, timing out a watch, or client shutdown never cancels. If cleanup cannot complete, operation ends `RecoveryRequired`.
- **Backpressure and limits:** hard frame bound `MaxFrameBytes = 8 MiB`; handshake/control `<= 64 KiB`; request `<= 1 MiB`; individual log line `<= 16 KiB`; terminal result bound by result contract (`<= 1 MiB` for first-party/schema) and history retained per operation (`MaxEventHistory = 512`) and operations (`MaxRetainedOperations = 256`). Per-stream queue bounded (e.g. 256 frames / 4 MiB); a stalled watcher gets a `StreamError(operation.resync-required)` or `ResyncRequiredEvent`, never an unbounded queue and never blocks the producing operation. Per-connection write queue overflow closes with `daemon.overloaded`; client reconnects. Max concurrent connections/streams enforced; oversize/malformed header closes with typed error.
- **Error mapping:** domain errors use `ApiError` codes unchanged (`ApiErrorMapper` preserves domain codes; `api.failed` only for truly unexpected exceptions). Transport/protocol errors use `DaemonErrorCodes` (`daemon.unavailable`, `daemon.unauthorized`, `daemon.protocol-mismatch`, `daemon.api-incompatible`, `daemon.frame-too-large`, `daemon.overloaded`, `daemon.shutting-down`, `daemon.reload-required`, `daemon.unsupported-method`, `daemon.connection-closed`). Client throws `ApiException`/a `DaemonClientException : ApiException` with the structured `ApiError`; never parses exception text. Diagnostics details stay structured maps; timestamps are stamped once by the host coordinator and never re-stamped by codec/client.
- **Client reconnection:** `Re.Daemon.Client` connection manager reconnects with bounded backoff, re-handshakes and resubscribes active state watches from last revision/epoch and operation watches from last sequence. Unary reads may retry; start calls reuse the same `IdempotencyKey` so a lost acknowledgement returns the existing operation rather than starting duplicate work. If daemon epoch changed, state emits resync; operation watch either replays durable history/terminal or reports `operation.not-found`/`operation.interrupted`. Auto-start may spawn the daemon once on initial connect if configured; never per operation.

---

## 6. Durable ledger bridge from W2 `IApplicationApi`

### 6.1 What is host-local vs persisted

| State | Location | Survives daemon restart? | Notes |
|---|---|---|---|
| Operation record: id, idempotency key, request fingerprint, kind/title, result contract, status, fraction/stage, timestamps, error/diagnostics, generation identity, terminal result bytes | Durable product store (`IOperationStore` component/table) | Yes | Start row written before work touches world. Terminal update + terminal event + in-flight removal atomic. |
| Bounded event journal: per-op sequence, progress/log/prompt/finished; redacted | Durable store, bounded (`512`/op; terminal always kept) | Yes (bounded) | Older replay → `operation.resync-required`; exact replay for retained events. Progress/log may be batched/coalesced; terminal flush is a barrier before ack/completion. |
| Pending prompts + answer TCS, cancellation CTS, running tasks, module objects, service graph | Host memory on operation/generation | No | Crash surfaces `RecoveryRequired`; answers become stale/finished. Disconnect does not lose. |
| Consent plans (`EffectPlanView`) | Computed on demand, not persisted | No | Hash binds inputs + payload + effects + `StateRevision` + catalog generation/digest + grants; host re-plans under process-wide lock; reload invalidates old plans. Persist only plan id/hash/generation in operation record/idempotency fingerprint. |
| Live subscribers / queue / in-memory event cache | Host memory | No | Rebuilt from durable journal on reconnect; backpressure bounded. |
| State revision/history/current catalog identity | `StateHub` memory + durable catalog/settings store | Revision history no; catalog yes | Epoch changes on daemon restart; cursor mismatch/resync. |
| Detached game sessions/process records | Existing `LocalProcessSessions` durable store | Yes | Launch operation may finish `RecoveryRequired`/terminal while session survives; daemon restart does not kill detached sessions. |
| Scheduled update policy and due window state | Settings store + operation idempotency records | Yes | Policy revision included in plan/fingerprint; scheduler state derived. |

Old `re.daemon/operation` and `re.daemon/command-history` rows: new store uses new component/table ids (`re.application/operation`, `re.application/operation-event`, `re.application/operation-idempotency`). One-way startup migration reads old in-flight rows as recovery input (kernel recovery still runs), seals them as `RecoveryRequired` without result, and **never reconstructs old command sessions as new operations**; legacy command-history rows are discarded (not compatible with typed events/results). No old-format wire/schema shim.

### 6.2 Operation identity and idempotency

- Replace `EffectPlanner.OperationId(kind, fingerprint)` as the durable public identity with:
  - **`OperationId`**: host-issued opaque id (`op_<ULID>`), unique for every accepted run; never parsed by clients.
  - **`IdempotencyKey`**: client-supplied key per user action (proxy generates one per call/retries reuse it; CLI/API callers may supply one), paired with kind + `RequestFingerprint` (inputs, plan hash, consent effect set, state revision, catalog generation). Same key + same fingerprint while live or within retention returns the existing handle/terminal; same key + different fingerprint → `operation.id-conflict`; expired key → new operation or explicit expiry error. Repeatable user actions use a new key, so installs/launches can run again without colliding with durable history.
- `OperationCoordinator.Start<T>` takes `IdempotencyKey`, `RequestFingerprint`, `ResultContract`, generation identity; it records the start row/event under the process-wide lock before launching work. The old W2 call sites in `ContentApi`, `GamesApi`, `AccountsApi`, `SettingsApi` switch from computing `OperationId` to supplying the fingerprint as idempotency key + result contract type; update tests accordingly.
- Work execution checks generation lease and re-plans effectful operations under the shared `EffectPlanner` lock before any effect. A preflight/start under lock validates grant; the operation also re-plans under the same lock before executing effects, as W2 does today.

### 6.3 Events, prompts, cancellation, state

- Durable sequence is assigned once under coordinator gate and persisted with each event; `OperationProgressEvent`/`OperationLogEvent`/`OperationPromptEvent`/`OperationFinishedEvent` reuse the typed events from `Re.Product.Api`. Sequence gaps only occur for bounded live queues; reconnect/replay detects gaps and requests replay. Terminal event is the last sequence and always retained.
- Prompt continuation is in-memory; prompt event is durable, secret answers are not. `AnswerPromptAsync` and `CancelOperationAsync` use the same coordinator validation as W2, now also reachable from any connected client. Invalidated prompt on operation finish/crash returns typed stale/finished errors.
- State subscriptions are process-local `StateHub`; every mutation publishes domain/catalog events as W2 does. Add a durable external-write revision check: one-shot CLI/module writes share the same product store and may not pass through the daemon `StateHub`; use a store data-version/durable mutation revision (or shared transaction bump) checked before daemon snapshots/streaming so an external write emits `ResyncRequiredEvent("state.external-write")`. Client re-queries all snapshots; page cursors bind query + generation + state revision and return `query.stale-cursor` with current generation/revision.
- Add `DaemonEpoch` to `StateCursor`/state identity; daemon restart invalidates cursors even if revision/catalog generation coincide.

### 6.4 W2 API implementation wiring

`ApplicationRuntime` becomes process `ApplicationCore` + generation `ApplicationApi`. The daemon `HostGeneration` exposes the single `IApplicationApi` backed by the current generation’s dependencies and the shared coordinator/state/planner. `Re.Daemon.Client` implements the same `IApplicationApi` over protocol: queries map to typed calls; methods returning `OperationHandle<T>` construct the in-process-shaped handle locally from `OperationStartedReply`, with `Completion` driven by watch stream deserialization and `Watch` delegating to the typed watch stream. No second coordinator, no `OperationSessionHost`, no `OperationEventHub`.

W2 does not yet define `IModulesApi` or generic module operations; S4 must not fill that gap with argv. Platform API v0 flows are wired now; generated module operation API/dispatch arrives with S5 generated handlers. The daemon exposes `module.operation.unavailable` for not-yet-typed operations rather than invoking CLI strings.

---

## 7. Placement: trusted in-process vs sandboxed worker

- `HostGeneration` builds a placement map from module execution metadata (and future generated descriptors): trusted release-member/non-isolated handlers execute in-process in the generation through the typed operation dispatcher; isolated/guest operations go only through `Re.Host/Sandbox` broker (`SandboxBroker`/`SandboxBrokerSession`) + `Re.Sandbox.Worker` via `Re.Platform.Local/Sandbox/SandboxExecutor`/`SandboxWorkerBridge`/`SandboxWorkerSession`.
- Missing helper, unqualified profile, denied authority, or closed worker admission returns typed `sandbox.unavailable`/sandbox refusal diagnostics; **never** fall back to in-process execution. Worker admission stays closed in S4; add a fixture/placement test rather than opening admission.
- Remove daemon-path child execution: no `Process.Start("rl", "--json ...")` for commands or isolated workers. Keep only process starts for (a) daemon autostart/upgrade and (b) game launch/detached sessions owned by `LaunchWorkflow`/`LocalProcessSessions`. Guard test scans `Re.Daemon`, daemon composition, and `Re.Application` for command-process spawning.
- `ActiveComposition.CreateIsolatedInvoker` remains CLI-only until S5 removes legacy `ModuleExecution.Isolated`; daemon must never call it.

---

## 8. CLI commands vs daemon

- **Passive CLI:** unchanged passive read models; no daemon required.
- **One-shot active CLI:** loads one generation in-process, creates `ApplicationCore` with ephemeral operation store, runs `IApplicationApi`/CLI plugin handlers, exits. No daemon ledger rows. If it writes durable state while a daemon is running, the shared durable state revision triggers daemon resync as above.
- **Daemon lifecycle CLI:** `rl daemon start|stop|status`, `rl ops list`, `rl attach`, `rl daemon cancel` are typed presenters over `Re.Daemon.Client` control/operations APIs; `daemon run` is hidden self-invocation. `rl daemon probe` is deleted; tests use a fixture operation or host.
- **Background/long work:** `--background` submits a typed operation with idempotency key; no `SubmitCommandAsync(argv)`. If no daemon is running, explicit start/autostart policy applies; do not silently spawn a child `rl` from a daemon generation.
- **Desktop/Avalonia:** `Rook.Desktop.Core` uses only `IApplicationApi` via `Re.Daemon.Client`; no argv assembly, no command form for platform screens, no label parsing. Flutter remains frozen until its S6 deletion path; do not port it or add a new Dart client.

---

## 9. Contracts to change or remove now (not wrap)

1. **`src/Re.Application/Operations/OperationSessionHost.cs`, `OperationSession.cs`, `OperationEventHub.cs`, `OperationLedger.cs`, `DaemonRecovery.cs`, `CommandSessionHost.cs`, `CommandHistory.cs`, `DaemonCommandHistory.cs`** — delete/replace with one `OperationCoordinator` + `IOperationStore`. Do not inject the old ledger into W2 coordinator or keep both histories.
2. **`src/Re.Application/Api/OperationCoordinator.cs`** — change from process-scoped private dictionary/history to durable store contract: start row before work, persisted sequence, terminal transaction, recovery load/seal, idempotency; remove `SerializeValue` `JsonElement` terminal path in favor of result contract codec; delete process-scoped v0 comments/assumptions.
3. **`src/Re.Application/Api/ApplicationRuntime.cs`** — split process `ApplicationCore` from generation `ApplicationApi`; share `StateHub`, `OperationCoordinator`, and `EffectPlanner` across generations. Current per-runtime planner/coordinator cannot be recreated on reload.
4. **Operation ID contract** — `EffectPlanner.OperationId(kind, fingerprint)` must no longer be the only identity; add opaque host-issued `OperationId` + `IdempotencyKey`/request fingerprint to start/ledger/idempotency. Update all W2 call sites and tests.
5. **`StateCursor` / `StateHub`** — add `DaemonEpoch` (and handshake/server epoch); current cursor can falsely match after daemon restart because revision resets. Also add external store-mutation detection/resync.
6. **`OperationFinishedEvent.Value: JsonElement?`** — remove as the wire/ledger result path; carry typed result contract identity and serialize typed result once through source-gen codecs. Generic module values use inline schema-validated value, never JSON strings. Keep `OperationOutcome<T>.Value` typed for in-process/proxy completion.
7. **`src/Re.Product/Api/ApplicationApiContracts.cs` / `AccountsOperationsSettingsContracts.cs`** — add `DaemonEpoch` to cursor/handshake, result contract metadata, `OperationSummary` fields as needed, and protocol error code constants; preserve existing `ApiError`/`ApiDiagnostic` as the single diagnostic type. Remove duplicate `DaemonCommandDiagnostic`, `DaemonFrame`, `DaemonCommandResult`, `CommandEnvelope` heuristics (old daemon/CLI edge only).
8. **`SettingsApi.SetSettingAsync` trust mode** — current synthetic `PublishCatalog` must be replaced by a real daemon generation reload/swap (or refusal) so advertised trust/catalog identity is not a lie.
9. **`src/Re.Module.Contracts/Application/DaemonContracts.cs`, `SubmitContracts.cs`, `IModuleBuilder.AddDaemonHandler`** — public contract 4 types cannot be removed before the coordinated S5 contract-5 cut without breaking existing packages. Freeze them, remove all new-daemon references, and delete atomically in S5. Do not create a new daemon submit handler around them.
10. **Endpoint/token path duplication** — unify into `DaemonEndpointPaths` (`%LOCALAPPDATA%` runtime root/endpoint; no `%APPDATA%` endpoint, no `ROOKD_TOKEN_FILE`/separate Dart token walk). Fix docs/scripts accordingly.
11. **`DaemonBackground.cs` / `DaemonProductPlugin.cs` argv wrappers / `DaemonCommands.cs` probe** — delete; CLI commands become typed presenters.
12. **Old `DaemonProtocol.Command`/`StartCommand`, proto RPCs, Dart `runCommand`/`startCommand`, generated command forms** — never added to new protocol; deleted with Flutter/Rust train.

---

## 10. Ordered cut list

Cuts 1–3 form one release train if possible (no external release between the ledger replacement and typed daemon cut); Cut 4 is the deletion train coordinated with S6.

### Cut 1 — `S4.1` Ledger/state contract rework (Re.Product + Re.Application)

**Files owned:** `src/Re.Product/Api/**`, new `src/Re.Product/DaemonEndpointPaths.cs`, `src/Re.Application/Api/ApplicationRuntime.cs`, `OperationCoordinator.cs`, `StateHub.cs`, `EffectPlanner.cs`, `OperationsApi.cs`, `ContentApi.cs`, `GamesApi.cs`, `AccountsApi.cs`, `SettingsApi.cs`, new `src/Re.Application/Operations/IOperationStore.cs` / `InMemoryOperationStore.cs` / `StoreOperationStore.cs`, `tests/Re.Application.Tests/Api/**`.

**Work/deletions:**
- Add `IOperationStore` (start/update/event/complete/load inflight/query/load events/idempotency/prune), in-memory and component-store implementations; make coordinator use it; add opaque IDs/idempotency, result contracts, durable-style recovery; add `DaemonEpoch` to `StateCursor`/`StateHub`; share `ApplicationCore` planner/state/coordinator; fix trust-setting reload contract.
- Delete/replace W2 process-scoped-only behavior and terminal `JsonElement` wire path; keep old daemon files temporarily only for Cut 3 train.
- **Tests:** ledger unit tests (start-to-terminal atomicity, replay exact from sequence, history trim/resync, idempotent duplicate/conflicting key, prompt stale/finished/secret redaction, cancel cleanup, restart recovery sealing), state epoch/resync and external mutation tests, API AOT context guard, cursor invalidation.

### Cut 2 — `S4.2` Host generation factory, in-process execution, placement (Re.LauncherHost + Re.Application + Sandbox seam)

**Files owned:** `src/Re.LauncherHost/HostRuntime.cs`, new `HostGeneration.cs`/`LauncherRuntime.cs`/`GenerationManager.cs`, `DaemonComposition.cs`, `ActiveComposition.cs` (daemon path), `LauncherHostOptions.cs`, `LauncherHost.cs`; `src/Re.Application/Api/**` integration; `src/Re.Host/Sandbox/**` and `src/Re.Platform.Local/Sandbox/**` placement glue; `tests/Re.Cli.Tests/LauncherHostTests.cs` or new `tests/Re.LauncherHost.Tests`.

**Work/deletions:**
- Add process-scoped `LauncherRuntime`/`ApplicationCore` construction and generation factory returning `HostGeneration` with `IApplicationApi`, module registry, placement map, generation lease, and disposal; wire W2 API into production for first time.
- Replace `DaemonModuleHost`/DaemonComposition reload loop with generation manager; delete raw scheduled-update workflow call and daemon `DaemonGateway`/CLI plugin creation from daemon runtime; ensure daemon path has no `ReCli`/Spectre dependency.
- Wire trusted in-process operation dispatcher and fail-closed sandbox dispatcher; guard no command process spawn in daemon/Application; add reload-lease test (old generation retained while operation runs, unloads after lease release).
- **Tests:** in-process API operations (queries, plan/consent, async progress/log/prompt/cancel) without child process; placement refuses sandbox-unavailable and never falls back; generation reload failure keeps old; catalog swap atomic; scheduled update creates one ledger operation/no duplicate on retry; latency/no-spawn check.

### Cut 3 — `S4.3` Typed protocol, server, client, CLI cutover, legacy boundary

**Files owned (new):** `src/Re.Daemon.Protocol/**`, `src/Re.Daemon/**`, `src/Re.Daemon.Client/**`; modified `src/Re.Cli.App/Program.cs`, `DaemonProductPlugin.cs` (rewrite to client presenters or delete), `PlatformComposition.cs`, `ProductUpdateService.cs`, `src/Re.Cli/Commands/Product/DaemonCommands.cs`, `ReCliApplication` daemon references; `scripts/package-cli.sh`/daemon scripts; new `tests/Re.Daemon.Tests/**` / protocol tests.

**Work/deletions:**
- Implement protocol codec/handshake/calls/events/state watch/control, client proxy + reconnection, `DaemonProcess` listener/auth/single-instance/recovery/stop/drain/reload/generation leases/scheduler/upgrade control.
- Delete old C# daemon stack: `DaemonProtocol.cs`, `DaemonServer.cs`, `DaemonClient.cs`, `DaemonGateway.cs`, `DaemonEndpoint.cs` (replaced), `CommandSessionHost.cs`, `OperationLedger.cs`, `OperationSessionHost.cs`, `OperationSession.cs`, `OperationEventHub.cs`, `DaemonRecovery.cs`, `CommandHistory.cs`, `DaemonCommandHistory.cs`, `DaemonBackground.cs`, old `ProcessDaemonLauncher` (moved), old daemon test files (`tests/Re.Application.Tests/Daemon*.cs`, `OperationEventHubTests.cs`, CLI daemon tests) after replacing with typed tests.
- **Transitional Flutter seam only if Flutter remains in main before S6:** run a frozen legacy listener on the old endpoint in the same `Re.Daemon` process, sharing the one coordinator/store and executing old commands in-process through the host (no `Process.Start(rl)`). It exists only in `src/Re.Daemon/Legacy/**`, is never referenced by `Re.Daemon.Protocol`/`Re.Daemon.Client`/Application, has a removal guard and is deleted in Cut 4. Prefer same-train Cut 4 to avoid this entirely.
- **Tests/gates:** real socket round-trip for every `IApplicationApi` method; handshake mismatch matrix; auth/endpoint parity Linux/Windows simulation; frame limits/truncation/malformed/oversize; no stringified JSON/AOT trim publish; concurrent clients; reconnect/replay/resync; prompt/cancel/timeout; backpressure/gap/large frames; single-instance/startup lock/stale socket/pid identity; stop/drain/reload/upgrade; scheduled operation; `grep`/assembly guard no `Process.Start` of `rl` in daemon/Application and no argv RPC in new protocol; CLI daemon presenter tests; first cached page p95 <=50 ms/no spawn measurement.

### Cut 4 — `S4.4` Rust edge, proto, old argv RPC deletion with S6

**Files owned (delete/update):**
- Delete `daemon/` (`Cargo.toml`, `Cargo.lock`, `build.rs`, `src/main.rs`, `backend.rs`, `rook_launcher.rs`, `tests.rs`, `.cargo/`, README).
- Delete `protocol/rook/v1/launcher.proto`; delete Dart proto under `apps/desktop/lib/src/protocol/**`, `grpc_launcher_gateway.dart`, Flutter `runCommand`/`startCommand`/`CommandForm` argv usage per S6; delete Flutter `FakeLauncherGateway` packaged fallback.
- Delete any transitional `src/Re.Daemon/Legacy/**` and old-wire tests/contracts; delete old `DaemonRequest`/`SubmitContracts`/`AddDaemonHandler` in S5 contract-5 cut (not before).
- Update scripts/packaging/gate/workflows: `desktop.sh`, `desktop.ps1`, `package-desktop.sh`, `package-windows.ps1`, `check-desktop-daemon.*`, `check-desktop-package.sh`, `check-windows-package.ps1`, `installer/rook.iss`, `release.sh` Cargo version checks, `gate.sh` daemon/cargo/desktop steps, `workspace/workspace.json`/CI Rust toolchain entries; remove `rookd` from bundles; retain `rl` + native helpers.
- Rewrite `docs/gui-contract.md`, `docs/architecture.md`, `docs/runbook.md`/packaging/security/known-gaps relevant sections; delete daemon README/proto docs. Keep only module schema/package artifacts under `protocol/`.

**Exact deletion explanation for old argv RPCs / Rust edge:**
- No `RunCommand`/`StartCommand` call/reply type exists in `Re.Daemon.Protocol`; no argv field, command form, `CommandEnvelope` parsing, or child `rl` spawn exists in new daemon. New clients cannot reach old RPCs.
- Rust `rookd` and proto/Dart are deleted with the Flutter client because they exist solely to expose argv RPCs to Flutter. No replacement language-neutral wire is built; the only shipping client is C# `Re.Daemon.Client`.
- The old daemon command session implementation is deleted when `Re.Daemon` cuts over; all new behavior goes through typed `IApplicationApi`. Any frozen legacy listener is a one-file old-wire projection sharing the same ledger and is deleted in Cut 4; it is not a shim around the new protocol and never appears in the target assemblies.
- Gate guards: no `rookd`, `launcher.proto`, `RunCommand`, `StartCommand`, `DaemonFrame`, `payload_json`, `data_json`, or `Process.Start` of `rl` in daemon/new-client/Application assemblies; no old command-frame tests remain.

---

## 11. Major risks and required checks

| Risk | Mitigation / gate |
|---|---|
| Generation unload while in-flight operation holds module types | Explicit `GenerationLease` per operation; reload keeps old generation until lease zero; test weak-reference unload only after operation terminal; no forced timeout unload. |
| Two truths via leftover old ledger or scheduled workflow | Delete old ledger/session classes in Cut 3; coordinator is sole owner; scheduled work goes through coordinator; grep guard forbids `OperationSessionHost`/`OperationEventHub`/`CommandSessionHost`; one `OperationStores` constructor path. |
| Token/endpoint drift | One `DaemonEndpointPaths` resolver used by `ProductPaths`, server, client, tests; Linux/Windows path/auth golden tests; docs assert `%LOCALAPPDATA%`; remove Dart/Rust path code. |
| Protocol version/skew | Wire/API major exact check, minor negotiation + capabilities, module-contract check; `DaemonEpoch` state reset; typed `daemon.incompatible`/`restart-required`; upgrade drain; no fallback old wire. |
| Secret leakage through prompts/ledger/logs | Prompt answers never persisted/evented; redaction before event/storage/wire; test secret prompt across replay/reconnect/crash; result/progress/log redaction. |
| Large frames/stalled clients | Bound header before allocation, per-stream bounded queues with resync/close, disconnect never blocks operation; large-frame/backpressure tests. |
| Durable ledger concurrency/retention | One coordinator gate + atomic store terminal transaction; bounded retention with terminal preserved; idempotency conflict tests; SQLite/store crash simulation. |
| CLI/daemon shared-store invisible mutations | Durable mutation revision/data-version observation emits resync; API snapshots/pages carry revision; test external write while daemon watches. |
| Old Flutter/Wire transition | Prefer same-train Cut 4; if transitional listener allowed, isolate, share coordinator, no child process, freeze and enforce deletion; never add dual-protocol sniffing to new client. |
| W2 scope gaps (no modules/update API) | Wire only declared W2 v0 surface; refuse uncovered module operations with typed unavailable; do not add argv fallback; S5 generated module operations supply the rest and desktop starts after typed client/API v0. |
| `Re.LauncherHost` transitional CLI/daemon references | Remove daemon path’s `ReCliPlugin`/`DaemonGateway`/`Re.Cli` dependency in Cut 2; keep only CLI active composition hooks; architecture guard updated in S7. |

---

## 12. Key plan deviation to flag

The current `cli-gui-cutover-plan.md` S4 timing seam says old command frames execute through an in-process host adapter until S6. That requires either (a) dual protocol handling on one endpoint / protocol sniffing, or (b) two daemon listeners/processes/session stacks. Both add the exact dual-path risk S4 is meant to remove, and old frames are the stringified/argv shape being retired. The clean design is to keep the legacy listener strictly as the old wire’s frozen ingress on the old endpoint in the same process/ledger, or better, land the old-wire deletion in the same release train as the Flutter cutover. The new typed endpoint/client never mixes with it, and no new command, UI screen, or test may use the legacy ingress.