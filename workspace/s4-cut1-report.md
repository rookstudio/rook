Implemented S4.1 Cut 1 in `/home/hoshi/Projects/_NEW_NEW_NEW_/dev/_rookstudio/rook`.

## What landed

**Durable operation store (`src/Re.Application/Operations/`)**
- `IOperationStore.cs` — `OperationRecord`, `IOperationStore` (start/update/append-event/complete/load-inflight/load/query/load-events/idempotency/prune), `OperationEventRetention`.
- `InMemoryOperationStore.cs` — process-scoped store for CLI one-shot/tests.
- `StoreOperationStore.cs` — component-store-backed store over existing `IStore` seam; components `re.application/operation` (one aggregate row containing record + bounded event journal) and `re.application/operation-idempotency`.
- `OperationStoreSupport.cs` — shared filtering/ordering/validation.
- Atomic terminal commit is one aggregate write (status, result payload, diagnostics, terminal event together); retention prunes oldest terminal rows and trims events while preserving terminal; idempotency rows repair from operation rows after a crash.

**Coordinator / runtime (`src/Re.Application/Api/`)**
- `OperationCoordinator.cs` rewritten over the store: durable start row before work, host-issued opaque `op_<ULID>` ids (`OperationIds.cs`), idempotency/request-fingerprint/result-contract conflict checks across restart, terminal completion barrier, exact sequence replay, history trim/resync, bounded retention eviction, `RecoverAsync` sealing in-flight `Pending`/`Running` operations as `RecoveryRequired` (`operation.interrupted`, no replay), typed outcome decode on replay, fail-closed `operation.result-unsupported`/`operation.result-unserializable`, and host-memory secret-answer redaction applied to logs/progress/prompt/error/diagnostics/result payload before storage.
- `ApplicationRuntime.cs`: split `ApplicationCore` (one `StateHub`, one `OperationCoordinator`, one `EffectPlanner`) from generation `ApplicationApi`; `CreateAsync` recovers before serving; `CreateApi` reuses the shared core; `CatalogReloadRequest`/`CatalogReloadResult` + `ReloadCatalog` dependency; `ExternalStateRevision` probe seam. No second coordinator/ledger per core.
- `StateHub.cs`: `DaemonEpoch` in snapshots/cursors/resync events, epoch-first resync (`epoch.changed`), external durable revision probe (`state.external-write`), resync events delivered without coalescing; snapshot/stream observe external mutations first.
- `SettingsApi.cs`: trust-mode change invokes the host `ReloadCatalog` contract only when wired; publishes the returned identity after success; rolls back the stored setting and returns `catalog.reload-failed` on failure/invalid result; no synthetic catalog for host runtimes. Local in-process synthesis remains only when no reload handler is wired (CLI one-shot per design).
- `EffectPlanner.cs`: removed `OperationId(kind, fingerprint)`; paging cursors now bind daemon epoch too.
- API call sites (`ContentApi`, `GamesApi`, `AccountsApi`) switched to fingerprint-as-idempotency-key `StartAsync`; `OperationFinishedEvent.Value` `JsonElement` path removed.

**Product contracts (`src/Re.Product/`)**
- `Api/OperationResultContracts.cs`: `OperationResultContract` + closed registry/codec over `ApplicationApiJsonContext`; fail-closed serialize/deserialize; defense-in-depth redaction for `LaunchOutcome`/`GameCard`.
- `Api/ApplicationApiContracts.cs`: `DaemonEpoch` on `Page<T>`/`StateCursor`, `StateResyncReasons`, new error codes (`operation.result-unsupported`, `operation.interrupted`, `catalog.reload-failed`).
- `Api/AccountsOperationsSettingsContracts.cs`: `OperationFinishedEvent` carries `ResultContract` instead of `JsonElement? Value`; `OperationSummary` carries result contract/idempotency/catalog/error/diagnostics; `StateEvent.DaemonEpoch`.
- `Api/ApplicationApiJsonContext.cs`: removed `JsonElement` registration; added `OperationResultContract`.
- `DaemonEndpointPaths.cs`: pure endpoint/token/pid/lock resolver (explicit profile/portable root, override, Unix XDG precedence, Windows `%LOCALAPPDATA%` only; host-OS-independent for Windows simulation).

**Tests (`tests/Re.Application.Tests/Api/`)**
- Updated existing API tests for host ids, `StartAsync`, epoch cursors, result contracts; 74 original API behaviors retained (repeat apply after cancel now uses a new request key per idempotency semantics).
- Added 21 tests: `OperationStoreLedgerTests.cs` (durable start-before-work, atomic terminal commit + component JSON roundtrip, reopen replay/typed decode, history trim/resync, retention eviction/idempotency expiry, explicit store prune, restart sealing/no replay/prompt expiry, idempotency across restart, concurrent starts, prompt secret redaction through log/result/store, cancel cleanup, unknown contract replay, core sharing), `StateEpochAndExternalMutationTests.cs` (epoch resync, external-mutation resync/cursor invalidation, cross-runtime epoch cursor invalidation), `DaemonEndpointPathsTests.cs`; extended JSON/AOT contract guard and trust reload/rollback tests.

## Files / LOC
New: `OperationResultContracts.cs` 179, `DaemonEndpointPaths.cs` 192, `IOperationStore.cs` 155, `OperationStoreSupport.cs` 116, `InMemoryOperationStore.cs` 250, `StoreOperationStore.cs` 351, `OperationIds.cs` 55, three test files 1,153. Reworked: `OperationCoordinator.cs` ~1,350, `StateHub.cs` 402, `ApplicationRuntime.cs` 367 (`EffectPlanner.cs`/`SettingsApi.cs`/API call sites/tests updated). Old daemon stack files untouched and still compile.

## Deviations / remaining Cut 2–4 debt
- **Event journal storage:** events are stored inside the `re.application/operation` aggregate row rather than separate `re.application/operation-event` rows, because the existing `ComponentStore` is per-entity atomic and terminal atomicity requires record + terminal event in one write.
- **Component registration (Cut 2):** `StoredOperationRecord`/`StoredOperationIdempotency` are internal to `Re.Application` (visible to `Re.LauncherHost`); Cut 2 must register them via a product plugin (and pass `StoreOperationStore` into `ApplicationCore.CreateAsync`).
- **External mutation probe wiring (Cut 2/3):** `StateHub`/`ApplicationApiDependencies.ExternalStateRevision` seam is tested with an injected revision; host runtime must wire it to the shared product store revision (e.g. SQLite `PRAGMA data_version`).
- **Trust reload handler wiring (Cut 2):** `ReloadCatalog` callback must be supplied by the daemon generation manager; local synthesis remains only for the CLI in-process runtime.
- **Async startup:** durable runtimes use `ApplicationCore.CreateAsync`/`ApplicationRuntime.CreateAsync` (recovers before serving); sync `Create` is documented for ephemeral/empty stores or must be followed by `RecoverAsync`.
- Cut 2 host generation factory/leases, Cut 3 typed protocol/server/client and old daemon deletion, Cut 4 Rust/Flutter deletion were intentionally not implemented.

## Verification (after last edit)
- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet build src/Re.Product/Re.Product.csproj --nologo -v:minimal` → succeeded, 0 warnings/errors.
- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet build src/Re.Application/Re.Application.csproj --nologo -v:minimal` → succeeded, 0 warnings/errors.
- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet test tests/Re.Application.Tests/Re.Application.Tests.csproj --nologo -v:minimal` → **415 passed, 0 failed** (API filter alone: 95 passed).
- `bash scripts/check-architecture.sh` → **ARCHITECTURE GREEN**.
- Earlier compile check of old daemon consumers: `Re.LauncherHost.csproj` and `Re.Cli.App.csproj` builds succeeded (0 warnings/errors).