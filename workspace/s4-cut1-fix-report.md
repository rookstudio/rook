Implemented the S4.1 Cut 1 review fixes in the owned Product/Application API, operation-store, and API/store test scope.

## Fix status

| Review finding | Status | What changed |
|---|---|---|
| **P1 idempotency/request fingerprint** | Fixed | Added optional `string? idempotencyKey = null` to every operation-start API contract; direct in-process calls generate a fresh key via `OperationIds.ResolveIdempotencyKey`, proxies/retries can reuse an explicit key. Added `EffectPlanner.RequestFingerprint` binding normalized inputs, kind, plan hash, consent effect set, state revision, catalog generation/digest. All `ContentApi`/`GamesApi`/`AccountsApi` call sites now pass full fingerprints; plan-first preflights capture the same state snapshot used to build the plan. `Matches` now includes `Kind` and contract equality. Tests cover repeat-after-terminal, explicit-key retries, changed state/catalog/consent conflicts, and kind conflicts. |
| **P1 structured result redaction** | Fixed | Removed raw `RedactSecretsText` over serialized JSON and removed `JsonSerializer.Serialize(secret)`. Added `Utf8JsonReader`/`Utf8JsonWriter` streaming redaction of JSON string values only, preserving property names, duplicate keys, booleans, numbers and null tokens; no reflection serializer. Tests cover `e`, `1`, `approved` property-name substrings, escaped/unicode secrets, booleans/numbers and durable restart/replay. |
| **P2 terminal/prune consistency** | Fixed | Terminal commit and best-effort pruning separated; in-memory entry stays nonterminal (`Completing`) until `CompleteAsync` succeeds; prune failure is swallowed after committed success and never synthesizes a failed terminal. Commit failure reconciles to a typed in-memory failure; if the terminal write actually committed before throwing, durable truth is adopted. Added failure injection for Complete/Prune/Append/Start, ambiguous post-commit errors, cancel/answer races during completion, duplicate completion, and cancellation after commit. |
| **P2 result-contract fail-closed + typed retrieval** | Fixed | `OperationResultContracts.TryGet` added; `For(Type)` now throws for unregistered types instead of synthesizing ids. `TrySerialize` requires registry membership; `TryDeserialize` validates registry membership and exact contract before the null-payload shortcut and rejects metadata-but-unregistered types. Live `AwaitCompletion<T>` validates contract/type like reopened `DecodeOutcome<T>`, returning typed `operation.result-unsupported` failures. Added public `IOperationsApi.GetOperationOutcomeAsync<T>` through `ApplicationApi`/`OperationCoordinator`; added primitive `OperationOutcome<T>` JSON metadata and reflection/AOT source guard. Tests cover malformed decode, unknown null-payload contracts, registry-missing types, live/reopen mismatches. |
| **P2 dangling idempotency bindings** | Fixed | `StoreOperationStore.FindIdempotentAsync` ignores and deletes bindings whose target row is missing/mismatched, then repairs from operation rows; `SaveIdempotencyAsync` replaces orphan bindings instead of first-binding-wins. `StartAsync` cleanup removes binding before operation and preserves the pair if binding cleanup fails; verifies final binding ownership and removes unbound rows on conflict. `PruneAsync` cleans orphan bindings and repairs bindings pointing at missing rows. In-memory store aligned. Tests cover dangling bindings, orphan repair, start cleanup after committed binding + thrown error, prune cleanup and recovery repair. |
| **P2 idle external mutation watcher** | Fixed | `StateHub.WatchAsync` now runs a bounded `PeriodicTimer` external-revision probe while idle (`externalProbeInterval`, default 500 ms) with clean cancellation and no busy loop. Probe exceptions are caught, reported through `externalProbeError`, emit one fail-closed `state.external-write` resync per fault episode, and never kill watchers. Added `ApplicationApiDependencies.ExternalStatePollInterval`/`ExternalStateProbeError`. Tests cover idle external writes, runtime-level wiring, probe faults/recovery and clean cancellation. |
| **P2 trust mutation serialization/rollback** | Fixed | Added process-core `TrustGate` shared across generation API views; trust-mode read/set/reload/publish is serialized. Cancellation before publication or after host swap restores the stored setting and performs a compensating reload validated against the original generation/digest/trust/contract identity with `CancellationToken.None`; rollback failures are reported with redacted details and no unloaded catalog advertised. Added `RequireCatalogReload` so host runtimes fail closed instead of synthesizing a catalog when no reload handler is wired. Tests cover concurrent trust changes, cancellation-after-swap (throw and return variants), rollback failures (identity and setting restore) and no-synthetic-host-catalog. |
| **P2/P3 operation page cursor invalidation** | Fixed | Increment `_mutation` on `Log`, `PromptAsync`, `AnswerPromptAsync` and accepted cancellation (`ReportProgress` and terminal paths already/correctly increment) so mutation-revision page cursors invalidate on summary changes. Tests cover progress/log/prompt/answer mutations. |
| **P3 cleanup/tests** | Fixed | Removed reflection redaction path and extended the source-gen/AOT guard test; added missing-Annotation/result tests; added terminal/store failure/concurrency tests, two-writer store-start serialization via store start gate, component registration metadata test, and result decode/trust/external probe tests. Old daemon stack files were left intact and compile as part of `Re.Application`. |

## Files / LOC

Main changed/new source files:
- `src/Re.Product/Api/OperationResultContracts.cs` 216
- `src/Re.Product/Api/AccountsOperationsSettingsContracts.cs` 329
- `src/Re.Product/Api/ContentContracts.cs` 345
- `src/Re.Product/Api/OverviewAndGamesContracts.cs` 225
- `src/Re.Product/Api/ApplicationApiJsonContext.cs` 146
- `src/Re.Application/Api/OperationCoordinator.cs` 1592
- `src/Re.Application/Api/StateHub.cs` 499
- `src/Re.Application/Api/SettingsApi.cs` 330
- `src/Re.Application/Api/ContentApi.cs` 1811
- `src/Re.Application/Api/GamesApi.cs` 626
- `src/Re.Application/Api/AccountsApi.cs` 356
- `src/Re.Application/Api/EffectPlanner.cs` 408
- `src/Re.Application/Api/ApplicationRuntime.cs` 393
- `src/Re.Application/Api/OperationIds.cs` 63
- `src/Re.Application/Api/OperationsApi.cs` 36
- `src/Re.Application/Operations/StoreOperationStore.cs` 540
- `src/Re.Application/Operations/InMemoryOperationStore.cs` 262

Tests added/updated under `tests/Re.Application.Tests/Api/`:
- New: `OperationIdempotencyContractTests.cs` 194, `OperationMutationCursorTests.cs` 102, `OperationTerminalAndStoreFailureTests.cs` 839, `ResultContractsAndRedactionTests.cs` 365, `StateWatchAndTrustConsistencyTests.cs` 421
- Updated: `AccountsApiTests.cs` 348, `ContentApiTests.cs` 836, `OperationsAndStateTests.cs` 896, `SettingsContractsAndGuardsTests.cs` 524

## API-surface additions S4Cut2Host must consume

Notified `S4Cut2Host` directly; integrate these in host files:
- `IOperationsApi.GetOperationOutcomeAsync<T>(string operationId, CancellationToken ct = default)` added (`Task<OperationOutcome<T>?>`); implement/delegate in `LeasedApplicationApi`.
- Every operation-start method in `IGamesApi`/`IContentApi`/`IAccountsApi` now has `string? idempotencyKey = null` before `CancellationToken ct = default`; update `LeasedApplicationApi` wrapper signatures.
- Set `ApplicationApiDependencies.RequireCatalogReload = true` on daemon/host runtimes.
- New optional dependencies: `ExternalStatePollInterval` and `ExternalStateProbeError` (wire to durable revision probe/logging).
- `OperationResultContracts.For(Type)` now throws for unregistered types; use `TryGet` for safe lookup. Components `StoredOperationRecord`/`StoredOperationIdempotency` still require host product-plugin registration.

## Verification (after last edit)

- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet build src/Re.Product/Re.Product.csproj --nologo -v:minimal` → succeeded, 0 warnings/0 errors.
- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet build src/Re.Application/Re.Application.csproj --nologo -v:minimal` → succeeded, 0 warnings/0 errors.
- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet test tests/Re.Application.Tests/Re.Application.Tests.csproj --nologo -v:minimal` → **456 passed, 0 failed, 0 skipped**.
- `MSBUILDDISABLENODEREUSE=1 ./workspace/with-build-lock.sh dotnet test tests/Re.Application.Tests/Re.Application.Tests.csproj --nologo -v:minimal --filter "FullyQualifiedName~Re.Application.Tests.Api"` → **136 passed, 0 failed, 0 skipped**.
- `bash scripts/check-architecture.sh` → **ARCHITECTURE GREEN**.

## Remaining Cut 2–4 debt

- Cut 2: register `StoredOperationRecord`/`StoredOperationIdempotency` via host product plugin; wire `ReloadCatalog`, `ExternalStateRevision`, `ExternalStatePollInterval`, `ExternalStateProbeError`; set `RequireCatalogReload`; consume the API additions above; add host-generated ComponentStore quarantine/registration integration coverage (this scope has metadata/registration assertions and store-level orphan/corruption tests only).
- Cut 3: typed protocol/Daemon.Client proxy must pass/reuse explicit idempotency keys per logical action, implement the typed terminal-result call over `GetOperationOutcomeAsync<T>`, and keep `OperationFinishedEvent` as contract metadata rather than carrying payload; old daemon/CLI wrappers remain untouched and `Re.Application` compiles the old daemon stack, but host/CLI wrapper builds were not rerun while S4Cut2Host is editing host files.
- Cut 4: Rust/proto/Flutter and old daemon deletion remain out of scope.