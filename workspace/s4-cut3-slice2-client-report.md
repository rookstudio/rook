Implemented `Re.Daemon.Client` and its client test suite.

## Delivered

**New `src/Re.Daemon.Client/**` — 14 `.cs` + `.csproj`, 3,636 LOC**
- `Re.Daemon.Client.csproj` — references only `Re.Daemon.Protocol` + `Re.Product`; `<IsAotCompatible>true</IsAotCompatible>`; `InternalsVisibleTo Re.Daemon.Tests`.
- `DaemonConnection.cs` — frame codec-based connect/handshake (token, wire/API/module/capability/minor negotiation, catalog expectations, non-RKD1/old-JSON/EOF → `daemon.restart-required`), single-writer bounded channel, single-reader multiplexing, bounded in-flight calls/streams, correlation ids with tombstones, cancellation/timeouts, ping→pong, stream slots, faulting/disposal.
- `DaemonConnectionManager.cs` — lazy single-flight connect, bounded-backoff reconnect, retry only safe reads/stream opens/idempotent starts, resync state + active state-watcher notification, autostart-once hook.
- `DaemonClient.cs` / `DaemonOperationHandle.cs` — full `IApplicationApi` proxy + `IDaemonControl` + `IAsyncDisposable`; idempotency key generation/reuse; operation watch reconnect/replay/gap reopen; state watch cursor tracking + overflow/epoch/resync passthrough; outcome decode; status/start/stop/drain/cancel-drain/reload/ensure-running.
- `DaemonStreams.cs` — bounded non-blocking queues; operation overflow → `operation.resync-required` + `StreamCancel`; state overflow → drop pending + synthetic `ResyncRequiredEvent(stream.overflow)`.
- `DaemonOperationResultCodec.cs` — closed `OperationResultValue` union decode, contract/type mismatch → `operation.result-unsupported`/`operation.result-unserializable` with merged diagnostics.
- `DaemonSocketTransport.cs` — Unix socket/token-file + Windows loopback-record transport with one re-read on refusal.
- `DaemonErrors.cs` — all refusals as sealed `ApiException` with redacted `ApiError`.
- `DaemonProcessLauncher.cs` / `IDaemonProcessLauncher.cs` — detached `rl daemon run` spawn seam (`--profile`/`--root`, log redirect, `/dev/null` stdin).
- `DaemonClientOptions.cs`, `DaemonClientStatus.cs`, `DaemonLifecycle.cs`, `IDaemonControl.cs`.

**New `tests/Re.Daemon.Tests/Client/**` — 9 files, 3,336 LOC, 68 tests**
- Deterministic in-memory duplex transport/scripted daemon harness (`ClientTestHarness.cs`) exercising real frame codec, handshake, multiplexing, streams and reconnect without a server.
- Coverage: handshake mismatch matrix/auth/capability/version/timeout/pre-typed/catalog resync; concurrent out-of-order calls, bounded calls, cancellation, timeouts, single-flight reconnect; operation/state watch ordering, replay, gaps, resync, epoch, overflow, tail-cancel; prompts/cancel/outcomes/control; handle completion/watch/failure/recovery; reconnect/retry/idempotency reuse; sealed `ApiException` mapping/redaction; launcher autostart/start/stop/status; AOT/source guard.

**Wiring edits only**
- `tests/Re.Daemon.Tests/Re.Daemon.Tests.csproj`: added `Re.Daemon.Client` ProjectReference.
- `rook.slnx`: added `src/Re.Daemon.Client/Re.Daemon.Client.csproj`.

No commits; no host/API/Protocol/server/CLI/scripts/docs files touched.

## Public API additions
- `DaemonClient : IApplicationApi, IDaemonControl, IAsyncDisposable` (ctor `DaemonClientOptions`; `Endpoint`, `RequiresResync`, `AcknowledgeResync()`, `DisposeAsync()`, all interface methods).
- `DaemonClientOptions` record (required `Paths`, `ModuleContractVersion`; `ClientId`, `ClientVersion`, `RequiredCapabilities`, `ConnectTimeout`, `HandshakeTimeout`, `CallTimeout`, `Launcher`, `AutoStart`, `AutoStartTimeout`, `ReconnectAttempts`, `ReconnectBaseDelay`, `ReconnectMaxDelay`, `ExpectedCatalogGeneration/Digest/TrustMode`; internal `Transport` test seam).
- `DaemonClientStatus` record (`Listening`, `Pid`, `PidAlive`, `Endpoint`, `Snapshot`, `IncompatibleReason`; `Compatible`, `Running`).
- `DaemonLifecycle` enum; `IDaemonControl`; `IDaemonProcessLauncher`; `DaemonProcessLauncher`.

## Verification (after last edit)
All run with `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh`:
- `dotnet build src/Re.Daemon.Client/Re.Daemon.Client.csproj --nologo -v:minimal` → **succeeded, 0 warnings, 0 errors**.
- `dotnet build tests/Re.Daemon.Tests/Re.Daemon.Tests.csproj --nologo -v:minimal` → **succeeded, 0 warnings, 0 errors**.
- `dotnet test tests/Re.Daemon.Tests/Re.Daemon.Tests.csproj --no-build --nologo -v:minimal` → **Passed 117 / Failed 0 / Skipped 0** (49 existing protocol + 68 new client tests; protocol tests unchanged).
- `dotnet test ... --no-build --filter "FullyQualifiedName~AotGuard|FullyQualifiedName~Client_sources_are_aot_safe|FullyQualifiedName~Client_project_is_aot_compatible"` → **Passed 5 / Failed 0** (protocol + client AOT/source/guard checks).

## Blueprint deviations
- Added `DaemonClient.RequiresResync` and `AcknowledgeResync()` (not in §3.4) to clear the catalog-mismatch mutation guard; it also clears when a new state watch opens at the current epoch/generation.
- `DaemonClientOptions` adds `HandshakeTimeout`, `CallTimeout` (30 s), reconnect/backoff settings, `ExpectedCatalog*` and internal `Transport`; `ModuleContractVersion` is `required` (caller supplies it) rather than defaulted.
- Operation handle `Completion` is a single cached task issued at handle creation, not lazy on first access: `OperationHandle<T>.Completion` is a `Task` field in the Product record and cannot be lazily materialized without changing that contract. One `GetOperationOutcomeCall` per handle.
- Catalog mismatch sets resync state, emits synthetic `ResyncRequiredEvent` to active state watchers, and blocks operation starts/single-step mutations with `daemon.reload-required` (details actual/expected); reads/plans remain allowed. Epoch-only changes rely on `ResumeDaemonEpoch` + server `ResyncRequiredEvent(epoch.changed)`.
- Client answers server `Ping` with `Pong` but does not initiate periodic idle pings.
- `GetStatusAsync`/`StartAsync`/`StopAsync` probes use a short-lived temporary connection so status/skew probing does not disturb the shared connection.
- `DaemonProcessLauncher` reuses the old detached `Process.Start` spawn shapes (blueprint's allowed exception); `Process.Start`/`ProcessStartInfo` are confined to that file and guarded by tests.

## Remaining Slice 2 server/CLI work
- `src/Re.Daemon` server assembly is not present yet: listener/auth/session dispatch/stream pumps/control/startup lock/recovery/legacy migration and real-socket integration tests (`Server/*`, lifecycle, recovery, backpressure, prompt/cancel, first-page latency).
- `Re.Cli.App` cutover: `Program.cs` `RunDaemon`, `PlatformComposition` constructing `DaemonClient`/`DaemonProcessLauncher` (paths + runtime log + profile/portable roots), `DaemonProductPlugin`, `ProductUpdateService` typed `IDaemonControl`, `Re.Cli` daemon commands/presenter rewrite, old stack deletion and test rewrites.
- Tooling: `tools/Re.Daemon.AotProbe`, `gate.sh` test list/baseline update, `scripts/check-architecture.sh` guards, and full `DaemonClient` ↔ real server roundtrip tests once the server lands.