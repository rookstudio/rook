Implemented Cut 3 Slice 2 Server assembly in `re/rook` (no commits, no workspace edits, no edits to existing host/API/Product/Protocol/Client/CLI/scripts/docs/old daemon stack).

## Files added/changed
- `src/Re.Daemon/` (14 files, ~3,800 LOC): `Re.Daemon.csproj`, `DaemonProcess.cs`, `DaemonProcessOptions.cs`, `DaemonEndpointListener.cs`, `DaemonEndpointProbe.cs`, `DaemonPeerIdentity.cs`, `DaemonConnectionSession.cs`, `DaemonCallDispatcher.cs`, `DaemonCallFrameReader.cs`, `DaemonWireWriter.cs`, `DaemonOutcomeMapper.cs`, `DaemonServerErrors.cs`, `Legacy/LegacyOperationMigration.cs`, `Legacy/LegacyStoreAccess.cs`.
- `tests/Re.Daemon.Tests/Server/` (11 files, ~3.75k LOC): harness + first-page fixture + raw/faulting transports, and 46 new Server tests across smoke, API roundtrip, handshake/auth, concurrency/backpressure, prompt/cancel, reconnect/replay/resync, endpoint/lifecycle, recovery/migration, malformed/oversize, guards/latency.
- `tests/Re.Daemon.Tests/Re.Daemon.Tests.csproj`: added `Re.Daemon` ProjectReference.
- `rook.slnx`: added `src/Re.Daemon/Re.Daemon.csproj` under `/Launcher/`.

## Implemented behavior
- Process/lifecycle: private runtime root, `DaemonLockFile` startup lease, live endpoint/PID/old-daemon probe before any recovery, stale cleanup, recovery + legacy migration under lock, `LauncherRuntime.CreateAsync` (one core/state hub/coordinator + generation manager), listener bind, per-run token/loopback endpoint record, verified PID, scheduler start, SIGTERM/Ctrl-C + external cancellation, bounded graceful shutdown with `StopCall(GraceSeconds, CancelActive)`, drain/cancel-drain/reload/status/ping/pong.
- Transport/session: Unix socket + loopback TCP endpoint modes, peer-UID check, per-connection single writer with bounded connection queue, bounded in-flight calls (32), streams (16), connections (16), per-stream frame/byte queues, handshake timeout, version/API/module-contract/capability/minor negotiation, constant-time token auth, unsupported-method mapping keeping connection open, malformed/oversize close-after-error, protocol error reply ordering.
- Routing: all 60 API calls + 5 control calls + streams mapped to closed Protocol unions; process-scoped operations/state on `Launcher.Core.Operations`/`StateHub`; generation-scoped calls resolve `Generations.Current.Api` per call; operation starts return handles without touching `.Completion`/`WaitAsync`, reuse lazy `WaitAsync` contract; outcome replies decode canonical records to the 17-type `OperationResultValue` union with 1 MiB + 64 KiB outcome headroom and bounded/redacted errors/diagnostics.
- Backpressure/resync: stalled operation/state watchers end only that stream with `StreamError` (`operation.resync-required` / `daemon.overloaded`), never blocking producers; stream cancel/disconnect does not cancel operations or prompts.
- Legacy: `re.daemon/operation` rows migrated one-way to sealed typed `RecoveryRequired` (`legacy:<id>` idempotency), `re.daemon/command-history` discarded, no argv/child spawning.

## Verification (commands run after last edit)
- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet build src/Re.Daemon/Re.Daemon.csproj -v:minimal --nologo` → Build succeeded, 0 warnings, 0 errors.
- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet test tests/Re.Daemon.Tests/Re.Daemon.Tests.csproj -v:minimal --nologo` → Passed: 178, Failed: 0, Skipped: 0 (132 existing Protocol+Client incl. Slice 2 Client tests + 46 new Server tests).
- `bash scripts/check-architecture.sh` → `ARCHITECTURE GREEN`.
- AOT/trim/single-file analyzer builds with `-p:BuildProjectReferences=false` on own code: `Re.Daemon.Protocol`, `Re.Daemon.Client`, and `Re.Daemon` → each 0 warnings, 0 errors. (A global `-p:EnableAotAnalyzer=true` build over the graph trips pre-existing reflection code in `Re.Module.Contracts`; out of scope. No `tools/Re.Daemon.AotProbe` exists in the repo, so no AOT probe publish could be run.)

## Public API / contract impact
- No public types added. `DaemonProcess` is internal (`RunAsync(HostRuntime, CancellationToken)`, `RunAsync(HostRuntime, CancellationToken, DaemonProcessOptions)`, `Create(...)`, `Ready`), exposed to `Re.Daemon.Tests` and `rl` via `InternalsVisibleTo` so Slice 3 `PlatformComposition.RunDaemonAsync` can call `DaemonProcess.RunAsync(runtime, ct)` after adding the project reference. No Product/Application/Protocol/Client public surface changes.
- Compatible with the new lazy `OperationHandle<T>.WaitAsync` contract (server never accesses `.Completion` or `.Watch`/`.WaitAsync`).

## Notes / deviations / remaining obligations
- Legacy component store is captured via a tiny internal host plugin (`LegacyStoreAccess`) using public `IActivationContext.Store`, because `PluginHost.Store` is internal to `Re.Host` without `Re.Daemon` IVT; no `Re.Host`/host edits were made.
- `DaemonProcessOptions` carries internal test seams (generation loader, endpoint override, clock, scheduler timing, external revision, history/retention, limits); defaults equal `DaemonLimits`/host defaults and are asserted by a guard test.
- `DaemonCallFrameReader` duplicates envelope validation for `Call` frames so an unknown valid discriminator maps to `daemon.unsupported-method` with the connection kept open (the closed Protocol union would otherwise report malformed); it also enforces the 64 KiB control-call budget.
- Connection-level write-queue saturation closes that connection (no best-effort overloaded frame can be queued); per-stream overflow remains a typed `StreamError`.
- Existing `Re.Cli.App`, presenter/plugin/`ProductUpdateService`, old daemon stack/tests, and `gate.sh`/test baseline are untouched — remaining Slice 3 (CLI cutover + old-stack deletion) and Slice 4/Cut 4 (architecture guards, test baseline, AOT probe if desired, Rust/proto/Flutter/desktop deletion each still need owners).