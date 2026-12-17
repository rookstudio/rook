## Cut 2 daemon runtime refactor — complete

### Implemented
- **Process-scoped runtime/core**
  - Added `LauncherRuntime`: builds the durable process host via `EnsureDaemonHostAsync`, registers durable operation/idempotency components through host-owned `OperationStoreHostPlugin`, creates one `StoreOperationStore`, one `ApplicationCore` (`CreateAsync` before serving, including recovery), one `DaemonEpoch`, and one `GenerationManager`.
  - Added `SqliteStoreRevisionProbe` for the shared-store external revision; excludes ledger rows so operation commits do not self-trigger stale plan hashes.
  - Added host-owned neutral daemon plugin (`DaemonGenerationPlatformPlugin`, `re.platform.playstats`) so daemon generations no longer depend on `Re.Cli`/`Spectre` or `PlayStatsProductPlugin`.
- **Generation factory and leases**
  - Added `LauncherGenerationFactory`, `HostGeneration`, `GenerationLease`, and `LeasedApplicationApi`.
  - API is generation-scoped over the one process core; operation-returning methods acquire a generation lease and release it on terminal completion.
  - Old generations remain alive while leases are active; `Retire` stops the scheduler, and disposal waits for leases to drain before releasing host/modules/services and collectible assembly load context.
  - Wrapper covers the latest S4Cut1Fix API: optional `idempotencyKey` on operation starts, `GetOperationOutcomeAsync<T>`, and `RequireCatalogReload = true`.
- **Generation manager / reload / drain**
  - Added `GenerationManager`: atomic candidate build, catalog + inventory publication with pointer rollback on publication failure, generation swap, old-generation retirement, reload failure retention, and `ReloadForTrustAsync` rollback semantics.
  - Added manager-level `DrainAsync`/`CancelDrain`: refuses new operation leases with `daemon.busy` while queries continue and waits for existing leases; not yet exposed through a typed daemon control endpoint (Cut 3).
  - Added `DaemonOperationScheduler`: replaces the raw scheduled-update workflow call; schedules one ledger-backed `scheduled.content-update` operation per `(game, policy, window)` with idempotency key derived from game/policy/window, skips live work, and does not duplicate on retry.
- **Placement / sandbox fail-closed**
  - Added `ModulePlacementMap` and `ModuleOperationDispatcher`: trusted modules run in-process; isolated modules dispatch through fail-closed sandbox seam and refuse `sandbox.unavailable`; unknown modules refuse `module.operation.unavailable`; no in-process fallback.
  - Added `FailClosedSandboxModuleDispatcher` in `src/Re.Platform.Local/Sandbox/SandboxModuleDispatcher.cs` with worker admission closed.
- **Composition cleanup**
  - `HostRuntime` no longer creates `DaemonGateway` or `ReCliPlugin`; `ActiveComposition` owns those CLI-only hooks and passes `DaemonGateway` via module-service configuration.
  - `DaemonComposition` now runs on `LauncherRuntime`/`GenerationManager` and starts scheduling before the legacy wire host.
  - `PlatformComposition` refuses daemon composition registration instead of installing CLI plugins.
  - Added neutral `HostEnvironment` (`HeadlessPrompt`, trust options) with active CLI hooks confined to `HostRuntimeEnvironmentFactory`.
- **Legacy behavior preservation**
  - Added `LegacyDaemonWireHost` bridge to keep the old daemon wire host/reload behavior working until Cut 3; reload now routes through `GenerationManager.ReloadAsync`.
  - Deleted obsolete `src/Re.LauncherHost/DaemonModuleHost.cs` and `tests/Re.Cli.Tests/DaemonModuleHostTests.cs`.
  - Updated `LauncherHostTests` daemon expectations; added `LauncherGenerationTestSupport` + `LauncherGenerationTests` (13 tests including production module unload, in-process API/consent/ledger, hosted progress/log/prompt/cancel, lease-retained reload, failed reload retention, atomic catalog publication rollback, drain, scheduled idempotency, placement refusal/no fallback, trust reload rollback, external revision resync, no-spawn guard, latency check).

### New files / LOC
- `src/Re.LauncherHost/`: `LauncherRuntime.cs` 184, `HostGeneration.cs` 679, `GenerationManager.cs` 317, `LauncherGenerationFactory.cs` 498, `DaemonOperationScheduler.cs` 261, `OperationPlacement.cs` 165, `HostedOperation.cs` 47, `HostEnvironment.cs` 122, `LegacyDaemonWireHost.cs` 127, `OperationStoreHostPlugin.cs` 26.
- `src/Re.Platform.Local/Sandbox/SandboxModuleDispatcher.cs` 58.
- `tests/Re.Cli.Tests/LauncherGenerationTestSupport.cs` 297, `LauncherGenerationTests.cs` 790.
- Modified: `HostRuntime.cs`, `ActiveComposition.cs`, `DaemonComposition.cs`, `LauncherComposition.cs`, `LauncherHost.cs`, `LauncherHostOptions.cs`, `PlatformComposition.cs`, `LauncherHostTests.cs`.

### Verification (after last edit)
- **Builds** (`MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh ...`): `Re.LauncherHost`, `Re.Host`, `Re.Platform.Local`, `Re.Cli.App`, `Re.Cli.Tests` — **0 warnings, 0 errors**.
- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet test tests/Re.Cli.Tests/Re.Cli.Tests.csproj --no-build --nologo -v:minimal` — **718 passed, 0 failed**.
- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet test tests/Re.Application.Tests/Re.Application.Tests.csproj --nologo -v:minimal --filter "FullyQualifiedName~DaemonReloadTests|FullyQualifiedName~DaemonSocketTests|FullyQualifiedName~DaemonCommandTests|FullyQualifiedName~OperationStoreLedgerTests|FullyQualifiedName~StateEpochAndExternalMutationTests|FullyQualifiedName~SettingsContractsAndGuardsTests"` — **66 passed, 0 failed**.
- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet test tests/Re.Platform.Local.Tests/Re.Platform.Local.Tests.csproj --nologo -v:minimal` — **131 passed, 0 failed**.
- `scripts/check-architecture.sh` — **ARCHITECTURE GREEN — game-free base, no upward references**.

### Remaining bridges / Cut 3–4 debt
- **Legacy wire bridge**: `LegacyDaemonWireHost` intentionally retains old `DaemonServer`/`OperationSessionHost`/`CommandSessionHost` paths, legacy daemon ledger row types, and the old argv child `rl` command-session path for wire compatibility; those old stack paths are outside new daemon generation/scheduler/dispatcher paths and must be deleted when Cut 3 replaces the wire protocol/server.
- **Legacy component bootstrapping**: `OperationStoreHostPlugin` still registers legacy `DaemonOperationRecord`/`DaemonCommandHistoryRecord` components alongside new durable operation components until the old daemon ledger is retired.
- **CLI hooks seam**: `ReCliPlugin` and `DaemonGateway` are now active-composition-only, but `HostEnvironment.cs` still lives in `Re.LauncherHost` and references `Re.Cli` for active CLI construction; move behind active CLI composition/remove when the last CLI hooks move. `PlatformComposition` daemon cases intentionally throw until the composition API is simplified.
- **Drain/control surface**: manager-level `DrainAsync` exists and is tested, but typed daemon control/protocol exposure belongs to Cut 3.
- **Sandbox execution**: placement and fail-closed refusal are wired; actual isolated worker admission remains closed. Full broker/worker dispatch belongs to later cuts.