## Result

All six rereview2 blockers/findings are fixed in the worktree; no commits made.

### Verification (after last edit)

| Command | Result |
|---|---|
| `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet build src/Re.Cli.App/Re.Cli.App.csproj --no-restore -v:minimal` | Build succeeded, 0 warnings, 0 errors (built `Re.Product`, `Re.Application`, `Re.Modules`, `Re.LauncherHost`, `rl`). |
| `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet test tests/Re.Cli.Tests/Re.Cli.Tests.csproj --no-restore -v:minimal` | Passed: 757/757 |
| `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet test tests/Re.Application.Tests/Re.Application.Tests.csproj --no-restore -v:minimal` | Passed: 464/464 |
| `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet test tests/Re.Modules.Tests/Re.Modules.Tests.csproj --no-restore -v:minimal` | Passed: 176/176 |
| `bash scripts/check-architecture.sh` | `ARCHITECTURE GREEN — game-free base, no upward references` |

### Per-blocker status

1. **Isolated launch extensions — fixed.**
   - Loader records `LaunchExtensionContribution` (`Extension`, `ModuleId`, `Execution`) and clears it on unload; `LauncherModuleSet.LaunchExtensionContributions` is populated for admitted extensions.
   - `GenerationManager.BuildApi` and `ActiveComposition` bind `LaunchWorkflow.ConfigureExtensionAuthorization`; authorization runs through `ModuleOperationDispatcher.AuthorizeContribution` (new optional declared-module ownership overload) before both `ExtendAsync` and `PrepareAsync`, outside the `launch.extension-failed` catch so refusals stay typed (`sandbox.unavailable`).
   - Tests: isolated extension refused by `PreviewLaunchAsync` and `LaunchAsync` with zero `ExtendAsync`/`PrepareAsync` calls; trusted extension still previews and prepares; direct workflow authorization test.

2. **Isolated `IGameStatusProvider` contributions — fixed.**
   - `StagedGameStatusRegistry` carries module id/execution into `GameStatusRegistry.AddProviderWithOwner`; `LauncherModuleSet.GameStatusProviders` records loader ownership.
   - `GameStatusRegistry.ListAsync` authorizes every provider before invoking any provider, refuses isolated metadata with typed `sandbox.unavailable`, applies dispatcher authorization to other providers, and authorizes every provider-returned game instance before it reaches callers. `StaticGamesSnapshot()` keeps loader bookkeeping from invoking providers.
   - `GenerationManager.BuildApi` and `ActiveComposition` install the dispatcher authorizer on `GameStatusRegistry`.
   - API snapshot reuse prevents gate-vs-read TOCTOU: added `ApplicationApi.ListGamesForModuleOperationAsync` and `GameTargetRegistry` snapshot overloads; updated overview/game card, targets/get/plan, launch plan target lookup, content profiles/resolve/deployment to use the gated snapshot. Workflow re-lists (doctor/launch/scheduler/content) still fail closed through registry-level provider/game authorization.
   - Tests: isolated provider refused across overview, targets, doctor, content profiles/resolve, launch preview, and scheduler with zero provider calls; trusted provider lists/inspects; switching provider that returns an isolated game on the second read is refused; staged module provider isolation/trust tests.

3. **Post-redaction terminal result bound — fixed.**
   - `OperationCoordinator.CompleteAsync` enforces UTF-8 byte length against `OperationResultContracts.MaxTerminalResultBytes` after `RedactResultPayload`; oversized redacted results clear `ResultPayload`, fail the operation with `operation.result-unserializable`, and record an error diagnostic.
   - Tests: near-bound secret expansion (700k `a` answers expanding past 1 MiB) fails closed and stores no payload; 300k answer expansion under bound stores a redacted payload within 1 MiB.

4. **Drain state across reload — fixed.**
   - Drain flag moved to `GenerationManager` (`_draining`, `IsDraining`); `ApplyDrainState` is applied under the manager lock after swap in initialize/reload; `DrainAsync`/`CancelDrain` synchronize flag and generation state.
   - Test: reload during drain creates a draining generation, refuses new operation starts (`daemon.busy`), serves queries, and allows starts after `CancelDrain`.

5. **Shutdown cancellation remainder / probe block — fixed.**
   - Added `OperationCoordinator.ActiveOperationIds()` enumerating all non-finished in-memory entries without paging or `QueryOperationsAsync`/`StateHub.Snapshot` store probing.
   - `CancelActiveOperationsAsync` cancels every active id while checking remaining shutdown budget.
   - Tests: 205 active operations all receive cooperative cancellation during bounded shutdown; a blocking revision probe is never invoked by shutdown and disposal stays within the grace budget.

6. **Timed-out dispose current generation — fixed.**
   - `GenerationManager.Current` now throws `ObjectDisposedException` when disposed, null, or pointing to a retired/disposed generation.
   - Existing timed-out-dispose test now asserts `Current` throws after bounded dispose before the reload gate is released.

### API / internal changes

- Public additions in `Re.Modules`: `LaunchExtensionContribution`, `GameStatusProviderContribution`, `LauncherModuleSet.LaunchExtensionContributions`, `LauncherModuleSet.GameStatusProviders`.
- Internal additions: `GameStatusRegistry.AddProviderWithOwner`, `ConfigureContributionAuthorization`, `StaticGamesSnapshot`; `LaunchWorkflow.ConfigureExtensionAuthorization`; `ApplicationApi.ListGamesForModuleOperationAsync`; `GameTargetRegistry` snapshot `ListAsync`/`FindAsync` overloads; `OperationCoordinator.ActiveOperationIds`; `GenerationManager.IsDraining`; `ModuleOperationDispatcher.AuthorizeContribution(..., declaredModuleId)`.
- Internal visibility: `Re.Application` → `Re.Modules`; `Re.Product` → `Re.Application`.
- Test-only: `Re.Cli.Tests.csproj` references `Re.Sample.Game` to construct an isolated-owned game type for the switching-provider test.
- No wire/contract interface signature changes to `IGameStatusRegistry`, `ILaunchExtension`, or `ILaunchExtensionRegistry`.

### Files / LOC

21 files touched; approximate LOC in this task (~520 production, ~650 tests; tracked diff stats available only for tracked files because several files are already untracked in the worktree):

- Production: `LauncherModuleLoader.cs` (~+43/-5), `StagedGameStatusRegistry.cs` (~+45/-4), `GameStatusRegistry.cs` (~+110/-5), `GameTargetRegistry.cs` (~+33/-1), `ApplicationRuntime.cs` (~+40/-12), `OverviewApi.cs` (~+8/-7), `GamesApi.cs` (~+45/-20), `ContentApi.cs` (~+10/-12), `OperationCoordinator.cs` (~+57), `LaunchWorkflow.cs` (+13), `OperationPlacement.cs` (~+5/-1), `GenerationManager.cs` (~+85/-35), `ActiveComposition.cs` (+32), plus two one-line IVT entries in csproj files.
- Tests: `OperationBoundsAndCanonicalOutcomeTests.cs` (~+80), `LaunchExtensionWorkflowTests.cs` (~+53/-2), `LauncherGenerationTestSupport.cs` (~+3/-1), `LauncherGenerationHardeningTests.cs` (~+510/-1), `StagedGameStatusRegistryTests.cs` (~+41/-2), `Re.Cli.Tests.csproj` (+1).

### Remaining Cut 3 / deferred work

- Server/client/CLI cutover and old daemon stack deletion remain with Cut 3 Slice 2/3 (including moving legacy components to `Re.Daemon/Legacy` and removing `OperationStoreHostPlugin`/`HostRuntime` legacy requirements; `DaemonGateway`/`ProcessDaemonLauncher` still host-side in `ActiveComposition`/`LauncherComposition`).
- Previously deferred findings remain: post-state-restore-failure test and runtime no-child-spawn guard for the legacy bridge beyond source scanning.