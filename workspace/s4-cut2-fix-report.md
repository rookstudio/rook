Implemented the S4 Cut 2 fixes in `/home/hoshi/Projects/_NEW_NEW_NEW_/dev/_rookstudio/rook`. No commits made.

## Blocker status

1. **Trust rollback identity contract — fixed (host + SettingsApi).**
   - `GenerationManager.ReloadForTrustAsync` now honors a compensating rollback signaled through an internal async-local reload context: it restores the exact previous catalog snapshot identity (generation, digest, published-at/descriptors), previous trust policy, and contract; disk catalog/inventory publication is republished under the restored identity.
   - `TrustForMode` recomputes `RequireRevocation` from the target mode + revocation cache instead of `_trust with { Mode = mode }`, so returning to permissive no longer inherits pinned’s `RequireRevocation=true`.
   - Forward trust reload publishes `CatalogChangedEvent` inside `_switchGate` (host owns publication); a failed forward reload makes rollback a no-op identity report; rollback accepts the host’s returned identity authoritatively when the forward result validated; concurrent reload cannot regress state; `GetSettingsAsync`/`GetSettingAsync` now serialize on `_trustGate`.
   - Added real host test `TrustReloadCancellationAfterSwapRestoresExactPreviousIdentityAndDisk` plus concurrent reload-vs-trust and settings-read serialization tests.

2. **Legacy wire host store compatibility — improved while retaining temporary bridge.**
   - `LegacyDaemonWireHost` now uses `runtime.Host.Store` (`ComponentStore`) for its legacy ledger/command history, matching the registered legacy component envelopes. Bridge remains transitional and is marked for Cut 3 deletion.

3. **Kernel/module recovery wiring — fixed.**
   - `HostRuntime` defers daemon `ModuleDelivery.Recover` until `LauncherRuntime` startup (which runs under the daemon startup lease in `DaemonComposition`); active CLI still recovers during host creation.
   - `LauncherRuntime` creates the core, runs kernel/module recovery + typed operation recovery **before** initial generation preparation; kernel/module summaries are folded as `recovery.kernel`/`recovery.module` diagnostics into every sealed `RecoveryRequired` typed row (`OperationCoordinator` internal recovery overload).
   - Legacy `DaemonRecovery` no longer runs a second kernel recovery.
   - Added typed crash/recovery test with non-empty kernel journal and empty legacy ledger, plus startup-lease deferral/refusal test.

4. **Legacy bridge second ledger / command spawner — intentionally not extended.**
   - Kept compiling for Cut 3; added `REMOVAL CONDITION` marker and guard test proving `CommandSessionHost.WithLedger` appears only in `LegacyDaemonWireHost.cs` and legacy types are absent from all new runtime/generation/scheduler files.

5. **Legacy reload failure — fixed.**
   - `LegacyDaemonWireHost` catches reload failures, logs, keeps the previous generation serving instead of exiting the daemon.

6. **Lease all generation-owned API calls — fixed.**
   - Every non-operation query/plan/doctor/search/accounts/settings call in `LeasedApplicationApi` now acquires a generation lease for its full call lifetime (`TrackCall`, drain-allowed so queries continue during drain). Operation starts still lease until terminal completion. Process-core coordinator operations (`QueryOperations`, `GetOperation`, `GetOperationOutcome`, `WatchOperation`, `Cancel`, `AnswerPrompt`) and shared `WatchState` are explicitly documented as process-core-only and not generation-pinned.
   - Added concurrent query/plan, doctor/content-search, lease-retention and production ALC-unload weak-reference tests (including `Set` and active lease).

7. **Reload/dispose race and post-publish rollback — fixed.**
   - `PublishCatalog` returns a reversible `CatalogPublication`; post-publish failures restore disk catalog pointer + inventory bytes.
   - `ReloadCoreAsync` rolls back `_current`, StateHub identity, trust, and disk on CAS/state/scheduler failures; retirement happens last.
   - `DisposeAsync` serializes on `_switchGate`; scheduling CTS creation/cancel/token reads synchronized under `_gate`.
   - Added reload/dispose race and post-publish failure rollback tests.

8. **Failed preparation activation leak — fixed.**
   - `LauncherGenerationFactory.PrepareAsync` catch now calls `moduleHost.DeactivateAsync()` before disposing loaded modules.
   - Added activation-leak test via post-activation fault injection asserting platform plugin ends `Disabled` and no active plugins remain.

9. **Bounded shutdown/drain — fixed.**
   - `GenerationManager.DisposeAsync` cooperatively cancels active coordinator operations, then waits only `ShutdownGrace` (default 5s; tests override) for leases/disposal; non-cooperative work leaves durable rows in-flight instead of hanging.
   - Added prompt-wait cancellation and non-cooperative operation bounded-exit tests.

10. **Scheduler planned path / metadata / consent — fixed.**
    - Removed direct `ContentUpdateWorkflow.ApplyAsync(confirmed:true)` from `DaemonOperationScheduler`.
    - Added internal `ApplicationApi.ApplyScheduledContentUpdateAsync` which pre-plans under `EffectPlanner`, verifies durable policy unchanged under planner lock, builds plan with policy revision/due window in input + diagnostics, validates synthesized stored-policy consent through `EffectPlanner.RequirePlan`, records `content.update.scheduled-policy` / `content.update.scheduled-consent` (policyRevision, dueWindow, planId, planHash, consentBasis) in operation diagnostics, and remains placement-gated.
    - Added scheduler preflight placement gate before the workflow inspects any game.
    - Added metadata/consent/durable-restart idempotency test and isolated scheduler refusal test.

11. **Fail-closed placement / typed API gating — fixed.**
    - `ModulePlacementMap.ResolveOwner` resolves module ownership across entry/plugin assemblies plus secondary assemblies in the module’s collectible load context/directory; dynamic or ambiguous contributable types return `Unknown`; unknown is refused (`module.operation.unavailable`) and never treated as host-trusted. Assembly references are weak to preserve unload.
    - `ModuleOperationDispatcher` gained fail-closed contribution dispatch/authorization; `ApplicationModuleDispatcher` wires it into internal `ApplicationApiDependencies.ModuleDispatcher`.
    - Typed API queries/plans/actions/doctor/overview/content/pack/update/accounts provider paths now run placement authorization before module work; scheduler and typed API refuse isolated/generated modules without in-process fallback.
    - Added multi-assembly/dynamic ownership test and typed-API/scheduler isolated-module refusal test.

## Additional gaps fixed
- `ExternalStatePollInterval` and `ExternalStateProbeError` wired in `BuildDependencies`; probe errors are logged via `LauncherRuntime.ReportExternalStateProbeError`. Added probe logging + idle polling resync test.
- `HostGeneration.StartOperationAsync` now maps `Canceled` (and Failed/other non-terminal) correctly; added canceled-status test.
- Indirect legacy spawner/removal-condition guard added.
- `PlatformComposition` daemon refusal test added.
- Scheduled file no longer contains direct workflow apply; cleanup removed unused scheduler fingerprint/progress code.

## API/file changes (Re.Application/Api only; no public contract change)
Internal-only additions/changes:
- `ApplicationRuntime.cs`: internal `IApplicationModuleDispatcher`, internal `ApplicationApiDependencies.ModuleDispatcher`, internal `CatalogReloadScope`/`CatalogReloadRollbackContext`, internal placement authorization helpers.
- `SettingsApi.cs`: trust read serialization + authoritative rollback/atomic publication logic.
- `StateHub.cs`: internal `InitializeCatalogForStartup`.
- `OperationCoordinator.cs`: internal recovery diagnostics overload + internal `OperationRunResult<T>.Canceled`.
- `ContentApi.cs`: internal `ApplyScheduledContentUpdateAsync` + scheduled planning/consent + placement gates.
- `GamesApi.cs`, `OverviewApi.cs`, `AccountsApi.cs`: placement authorization gates.
No edits to `Re.Application/Operations/**` or `Re.Product/**`; `PublicApi` snapshot test remains green.

## Files / LOC (current)
- `src/Re.LauncherHost/`: `GenerationManager.cs` 561, `HostGeneration.cs` 749, `LauncherGenerationFactory.cs` 587, `LauncherRuntime.cs` 259, `OperationPlacement.cs` 377, `DaemonOperationScheduler.cs` 252, `HostRuntime.cs` 596, `DaemonComposition.cs` 87, `LegacyDaemonWireHost.cs` 132, `HostedOperation.cs` 47.
- `src/Re.Application/Api/`: `ApplicationRuntime.cs` 485, `SettingsApi.cs` 408, `StateHub.cs` 524, `OperationCoordinator.cs` 1612, `ContentApi.cs` 2061, `GamesApi.cs` 640, `AccountsApi.cs` 364, `OverviewApi.cs` 198.
- `tests/Re.Cli.Tests/`: `LauncherGenerationTests.cs` 1697 (+19 tests), `LauncherGenerationTestSupport.cs` 392, `LauncherHostTests.cs` 444.
- `src/Re.Platform.Local/Sandbox` unchanged (existing `FailClosedSandboxModuleDispatcher` used by host placement).

## Verification (after last edit)
- Builds via `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet build <proj> --nologo -v:minimal` for `Re.LauncherHost`, `Re.Platform.Local`, `Re.Application`, `Re.Cli.App`, `Re.Cli.Tests` — **0 warnings, 0 errors**.
- `dotnet test tests/Re.Cli.Tests/Re.Cli.Tests.csproj --nologo -v:minimal` — **737 passed, 0 failed**.
- `dotnet test tests/Re.Application.Tests/Re.Application.Tests.csproj --nologo -v:minimal` — **456 passed, 0 failed**.
- `dotnet test tests/Re.Platform.Local.Tests/Re.Platform.Local.Tests.csproj --nologo -v:minimal` — **131 passed, 0 failed**.
- `dotnet test tests/Re.Module.Sdk.Tests/Re.Module.Sdk.Tests.csproj --nologo -v:minimal --filter "FullyQualifiedName~PublicApi"` — **1 passed, 0 failed**.
- `bash scripts/check-architecture.sh` — **ARCHITECTURE GREEN**.

## Remaining legacy Cut 3 deletions
- `LegacyDaemonWireHost.cs` (second legacy session/event ledger adapter, command-session spawner, legacy reload loop).
- Legacy component registrations in `OperationStoreHostPlugin` / `HostRuntime.EnsureDaemonHostAsync`: `DaemonOperationRecord`, `DaemonCommandHistoryRecord`.
- Old `Re.Application/Operations/**` daemon stack (`DaemonServer`, `DaemonClient`, `DaemonGateway`, `DaemonProtocol`, `OperationSessionHost`, `OperationEventHub`, `OperationLedger`, `CommandSessionHost`, `CommandHistory`, `DaemonRecovery`, etc.) and `DaemonCommandHistory.cs`/CLI argv wrappers.