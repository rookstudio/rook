Implemented the S4 Cut 2 hardening and §5.3 host/API prerequisites in `rook`; no commits made. `Re.Daemon.Protocol` / `Re.Daemon.Tests` / `rook.slnx` were not touched.

## Per-blocker status

1. **Production scheduler lifecycle + durable dedup — fixed.**
   - `GenerationManager` now constructs/attaches one `DaemonOperationScheduler` per generation with `launcher.Time` and `HostGeneration.Store`; reload starts the next scheduler and retires/stops the old one.
   - `HostGeneration.StartScheduler` fails with `InvalidOperationException` when no scheduler is attached or the generation is retired; `GenerationManager.StartScheduling` fails when no current generation exists.
   - Added durable `ScheduledOperationDedupRecord` component (`re.launcher/scheduled-operation-dedup`, registered in `OperationStoreHostPlugin`), keyed by game/policy-revision/due-window, independent of operation retention eviction. Scheduler checks/records it around starts; excluded from external revision probe.
   - Hardening tests: `ProductionSchedulerStartsThroughLauncherRuntimeAndRollsOverOnReload`, `ScheduledUpdateDedupSurvivesRetentionPruneAndRuntimeRestart`.

2. **Bounded drain/shutdown — fixed.**
   - `HostGeneration` tracks `ActiveOperations` separately from query/call `ActiveLeases` via operation leases.
   - `GenerationManager.DrainAsync` waits only on `ActiveOperations` and releases `_switchGate` before waiting.
   - `DisposeAsync` bounds gate wait, cancellation callbacks, and generation grace within one shutdown budget; abandoned reloads are rolled back/retired on completion; `OperationCoordinator.CancelOperationAsync` cancels asynchronously outside the coordinator lock.
   - Tests: `DrainWaitsOnlyForActiveOperationsAndDoesNotBlockReload`, `DisposeIsBoundedWhileReloadHoldsTheSwitchGate`, `DisposeIsBoundedByBlockingCancellationCallbacks`, `DisposeIsBoundedWhileDrainWaitsForActiveOperation`.

3. **External probe fail-closed — fixed.**
   - `SqliteStoreRevisionProbe.Read` no longer swallows SQLite/IO failures; absent store still returns `0`, while failures reach `StateHub` → logged via `LauncherRuntime.ReportExternalStateProbeError` + fail-closed `state.external-write` resync.
   - Ledger rows (`re.application/operation*`, `re.daemon/*`, scheduled dedup) remain excluded from normal revision.
   - Tests: `ProductionProbeCorruptStoreLogsAndEmitsFailClosedExternalWriteResync`, `RevisionProbeExcludesLedgerRowsAndSurfacesStoreFailures`.

4. **Fail-closed placement for module contributions — fixed.**
   - Added sync `IApplicationModuleDispatcher.Authorize` / `ModuleOperationDispatcher.AuthorizeContribution` and `ApplicationApi.Require`/`AuthorizeDependency` gating for all resolved services and probes before invocation; unknown/isolated contributions refuse with typed `module.operation.unavailable`/`sandbox.unavailable` without in-process fallback.
   - Gated overview stats/accounts/providers, account directory/service/broker/provider paths, doctor (including `ProductDoctor.Probes`), local identity, settings, targets/checkpoints, content/lifecycle services.
   - Host-owned doctor assembly now composes host probes + module probes (probes placement-gated), without seeding conflicting account services that would block `Re.Module.Accounts`.
   - Test: `IsolatedModuleServicesRefuseOverviewAccountsDoctorProbesLocalIdentityAndTypedServices`.

5. **Cut 3 prerequisites (§5.3) — delivered.**
   - `LauncherHostOptions.RunDaemon` added; daemon branch calls it and fails clearly if absent. `Program.cs` wires `PlatformComposition.RunDaemonAsync` → existing `DaemonComposition.RunAsync` to preserve pre-Cut-3 behavior. Test: `LauncherHostDaemonBranchUsesRunDaemonCallback`.
   - `InternalsVisibleTo`: `Re.LauncherHost` → `Re.Daemon`, `Re.Daemon.Tests`; `Re.Application` → `Re.Daemon` (and `Re.Cli.Tests` for internal test seams); `Re.Platform.Local` → `Re.Daemon`, `Re.Daemon.Client`, `Re.Daemon.Tests`.
   - `ProductPaths`: added internal `DaemonEndpointInfo`, `DaemonToken`, `DaemonLock` backed by `DaemonEndpointPaths` (new internal `ResolveForRuntimeRoot`), `DaemonSocket`/`DaemonPid` delegate; portable/profile roots ignore ambient override, env XDG/runtime layout aligned. Tests updated/added in `ProductPathsTests`.
   - `OperationCoordinator.GetOperationOutcomeRecordAsync` public non-generic accessor added; live outcomes (`handle.Completion`, `GetOperationOutcomeAsync<T>`, record accessor) now decode canonical redacted payloads consistently with reopened reads. Removed raw live `Value` from internal completion record.
   - `LauncherRuntime` constructs core with history `512` / retention `256`; `OperationCoordinator.Log` truncates to 16 KiB UTF-8 without splitting code points; `OperationResultContracts.TrySerialize` rejects >1 MiB with typed `operation.result-unserializable`; unreachable `GameCard` serialization branch removed.
   - `ApiErrorCodes.DaemonBusy` / `ModuleContractMismatch` added; host lease error now uses `ApiErrorCodes.DaemonBusy`.
   - Linked prompt CTS disposed; operation entry CTS disposed at terminal commit/eviction; cancellation asynchronous.
   - Public baselines deliberately updated for `PublicApi.Re.Product.txt` (`DaemonBusy`, `ModuleContractMismatch`) and `PublicApi.Re.Application.txt` (`GetOperationOutcomeRecordAsync`). No new public surface in `Re.Platform.Local`.

6. **Additional correctness/tests — fixed.**
   - Trust rollback: `GenerationManager` keeps bounded generation-identity history, so concurrent manual reload before/during forward trust reload still restores the exact original trust/catalog snapshot identity when descriptors are publishable (fresh coherent identity otherwise). Test: `TrustRollbackAfterConcurrentManualReloadRestoresExactOriginalIdentity`.
   - Added `AfterSwapHook` and test `PostSwapStatePublicationFailureRestoresPointerDiskAndState` covering failure after pointer swap + StateHub publication, restoring current generation, StateHub identity, disk catalog pointer/inventory, and disposing the failed generation.
   - All re-review test gaps covered: production scheduler, query-lease drain, bounded shutdown/concurrent reload/drain/dispose, probe failure, isolated non-game placement, scheduler retention/restart, trust interleaving, post-swap failure.
   - Legacy component registration migration remains intentionally in host (`OperationStoreHostPlugin` / `HostRuntime.EnsureDaemonHostAsync`) for Cut 3 Slice 3; legacy bridge remains compiling.

## Files changed (key LOC)

New tests:
- `tests/Re.Cli.Tests/LauncherGenerationHardeningTests.cs` 813
- `tests/Re.Application.Tests/Api/OperationBoundsAndCanonicalOutcomeTests.cs` 215

Modified production (key):
- `src/Re.LauncherHost/GenerationManager.cs` 744
- `src/Re.LauncherHost/HostGeneration.cs` 792
- `src/Re.LauncherHost/DaemonOperationScheduler.cs` 351
- `src/Re.LauncherHost/LauncherRuntime.cs` 298
- `src/Re.LauncherHost/OperationPlacement.cs` 426
- `src/Re.LauncherHost/LauncherGenerationFactory.cs`
- `src/Re.LauncherHost/HostRuntime.cs`
- `src/Re.LauncherHost/OperationStoreHostPlugin.cs` 44
- `src/Re.LauncherHost/LauncherHost.cs`, `LauncherHostOptions.cs`, `Re.LauncherHost.csproj`
- `src/Re.Application/Api/OperationCoordinator.cs` 1682
- `src/Re.Application/Api/ApplicationRuntime.cs` 511
- `src/Re.Application/Api/OverviewApi.cs` 207
- `src/Re.Application/Api/AccountsApi.cs` 378
- `src/Re.Application/Api/GamesApi.cs` 641
- `src/Re.Application/Api/ContentApi.cs` 2064
- `src/Re.Application/Doctor/ProductDoctor.cs`, `Re.Application.csproj`
- `src/Re.Product/Api/ApplicationApiContracts.cs` 511
- `src/Re.Product/Api/OperationResultContracts.cs` 226
- `src/Re.Product/DaemonEndpointPaths.cs`, `Re.Product.csproj`
- `src/Re.Platform.Local/ProductPaths.cs` 335, `Re.Platform.Local.csproj`
- `src/Re.Cli.App/Program.cs`, `PlatformComposition.cs`
- `tests/Re.Cli.Tests/LauncherGenerationTestSupport.cs`
- `tests/Re.Platform.Local.Tests/ProductPathsTests.cs`
- `tests/Re.Application.Tests/Api/OperationStoreLedgerTests.cs`
- `tests/Re.Module.Sdk.Tests/PublicApi.Re.Product.txt`, `PublicApi.Re.Application.txt`
- `tests/Re.Application.Tests/Re.Application.Tests.csproj` (no change; note only file list above)

## Verification (after last edit)

Commands all run with `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh`:

- `dotnet build src/Re.Cli.App/Re.Cli.App.csproj --nologo -v:minimal` → **succeeded, 0 warnings, 0 errors**
- `dotnet test tests/Re.Cli.Tests/Re.Cli.Tests.csproj --nologo -v:minimal` → **749 passed, 0 failed**
- `dotnet test tests/Re.Application.Tests/Re.Application.Tests.csproj --nologo -v:minimal` → **461 passed, 0 failed**
- `dotnet test tests/Re.Platform.Local.Tests/Re.Platform.Local.Tests.csproj --nologo -v:minimal` → **133 passed, 0 failed**
- `dotnet test tests/Re.Module.Sdk.Tests/Re.Module.Sdk.Tests.csproj --nologo -v:minimal --filter "FullyQualifiedName~PublicApi|FullyQualifiedName~BundledContractApiTests"` → **14 passed, 0 failed**
- `bash scripts/check-architecture.sh` → **ARCHITECTURE GREEN**

## Remaining Cut 3 work / prerequisites

- Cut 3 project/server/client/CLI cutover itself: `Re.Daemon`, `Re.Daemon.Client`, typed server sessions/control/dispatcher/streams, `DaemonProcess`, typed client proxy, CLI presenter and `ProductUpdateService` control migration.
- Legacy deletion still pending Cut 3: `LegacyDaemonWireHost.cs`, `DaemonComposition.cs`, host `ProcessDaemonLauncher.cs`, `DaemonCommandHistory.cs`; legacy `Re.Application/Operations/**` daemon stack (`DaemonServer`, `DaemonClient`, `DaemonGateway`, `DaemonProtocol`, `DaemonEndpoint`, `DaemonStartupLock`, `DaemonPidFile`, `DaemonRecovery`, `OperationSessionHost`, `OperationEventHub`, `OperationLedger`, `CommandSessionHost`, `CommandHistory`, `CommandEnvelope`, etc.); legacy component registrations/validation in `OperationStoreHostPlugin.cs` / `HostRuntime.EnsureDaemonHostAsync`; legacy tests; Cut 4 Rust/Flutter old wire if same release train.
- `PlatformComposition.RunDaemonAsync` currently preserves the old `DaemonComposition` behavior until Cut 3 replaces it with the typed `Re.Daemon.DaemonProcess.RunAsync` callback.