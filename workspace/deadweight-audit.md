# Rook deletion / dead-code audit (read-only)

Status: audit for deletion register · Owner: rook · Read next: [cli-gui-roadmap.md](cli-gui-roadmap.md)

Method: static `grep`/`glob`/`read` across `/home/hoshi/Projects/_NEW_NEW_NEW_/dev/_rookstudio/rook` only; no builds, tests, or edits. “Unused” below means no in-repo production reference found; public APIs may still be consumed by sibling repos (`rook-modules`, `rook-games`, `rook-core`), so those are marked accordingly.

## Summary

- **No ownerless C# `TODO`/`FIXME`/`HACK` markers** in `src/`; only stale/legacy compatibility comments and one stale “for now” comment at `src/Re.Modules/LauncherModuleLoader.cs:36`. Flutter TODOs are in generated CMake and the `prism_ui` submodule.
- Biggest removable mass is **Flutter desktop + generated Dart payloads/proto + `prism_ui` (~40k+ lines)**, deferred to Phase 5/needs-design.
- Biggest safe deletion with no production callers: **`ModuleCatalogReadModels.cs` (`ModuleCatalogReadModel` + `ModuleObservationStore`, 816 lines, tests only)**.
- Biggest near-term duplicate stack: **passive CLI/read-model layer (~2.5–3k lines)**; it reimplements declarations, parsing, validation, presentation, and group synthesis that exist in `ReCliApplication`/active commands.
- No dead environment switches found; `RL_BACKEND`/`RL_REQUIRE_DAEMON` are dev fallback switches and `RL_MODULE_WORKER*` are legacy isolated-worker switches scheduled for Stage 3.
- Two unused package references found: `Microsoft.Extensions.Logging.Abstractions` in `Re.Module.Contracts` and `Re.Kernel` (no `ILogger`/`Logging` usage in either project or API baselines).

## Ranked register (LOC removed + complexity removed + risk)

| Rank | Candidate | Approx LOC | Risk | Phase |
|---|---|---:|---|---|
| 1 | Flutter desktop shell + Flutter packaging + `prism_ui` | ~40k+ | High | Phase 5 |
| 2 | Flutter generated payloads + `Re.PayloadGen` + `payload-schemas.json` (overlaps `Re.ContractGen`) | ~27k generated + ~700 generator | High | Phase 5 / Stage 3 |
| 3 | Flutter hand models + fake backend runtime fallback | ~2.5k | Medium | Phase 5 |
| 4 | Passive CLI/read-model duplicate stack | ~2.5–3k | Medium | Phase 0/2 |
| 5 | `LegacyRootImport` + plugin + tests | ~1.6k | Medium | Stage 3 |
| 6 | `ModuleTestHost` + SDK testing bundle | ~1.2k | High | Stage 3 |
| 7 | Legacy isolated worker/self-hosted protocol | ~700 | Medium/High | Stage 3 |
| 8 | Legacy signature/schema/package compatibility in trust/manifest/loader | ~600 | High | Stage 3 / Cut 3b owned |
| 9 | Duplicate read-model stores/validators/age helpers | ~500 | Medium | Phase 0/2 |
| 10 | Duplicate presentation/result paths | ~450 | Medium | Phase 0/2/3 |
| 11 | Legacy contract compatibility fields/callbacks/type forwards | ~400 | Medium/High | Phase 3 / Stage 3 |
| 12 | Hardcoded group/root/help metadata | ~250 | Low/Medium | Phase 0 |
| 13 | Rust gRPC edge + proto + Dart gateway/protocol | ~5–6k | High | Phase 4/5 needs-design |
| 14 | `ModuleCatalogReadModels` (test-only internal) | 816 | Low | Safe now |
| 15 | Unused Logging package refs | 2 lines | Low | Safe now |

---

## Safe-now deletions

### S1. `src/Re.Modules/ModuleCatalogReadModels.cs:16-358, 360-816` — ~816 LOC (plus `tests/Re.Modules.Tests/ModuleCatalogReadModelTests.cs`, ~300 LOC)
- **Why dead:** `ModuleCatalogReadModel`, `ModuleCatalogPageRequest`, `ModuleObservation*`, `ModuleObservationStore` have **no production callers**; grep finds them only in this file and `ModuleCatalogReadModelTests.cs`. `ModuleCatalogStore` remains used by `ModuleInventoryReadModel`/loader/projection.
- **Depends on it:** only `tests/Re.Modules.Tests/ModuleCatalogReadModelTests.cs`; docs `workspace/sandbox-roadmap.md` mentions catalog pages/observation foundation.
- **Safe deletion conditions:** confirm Phase 2 passive catalog pagination/observation store is not planned to use this shape (or delete and re-add later); remove tests + update roadmap/friction; run `Re.Modules.Tests` and passive CLI tests. Internal only; no public API baseline impact.
- **Risk:** Low mechanically; Medium only because it was a documented Cut 1d foundation.
- **When:** Phase 0/6 immediately if orchestrator agrees; otherwise keep and wire.

### S2. Unused package references: `src/Re.Module.Contracts/Re.Module.Contracts.csproj:23` and `src/Re.Kernel/Re.Kernel.csproj:21` — 2 lines
- **Why dead:** Neither project has any `ILogger`/`Logging`/`NullLogger` usage in source or `PublicApi.*.txt` baselines (grep across both projects found only the csproj lines). `Re.Module.Sdk.csproj:33` has its own Logging package ref; `Re.Host`/`Re.Application` logging comes through their existing dependencies.
- **Depends on it:** package restore graph only; verify consumers (`Re.Module.Sdk` bundles its own ref; `Re.Module.Contracts` API exposes no logging types).
- **Safe deletion conditions:** remove both refs, verify restore/build and scoped tests (`Re.Module.Sdk.Tests`, `Re.Kernel.Tests`, `Re.Cli.Tests`), confirm no public API baseline change.
- **Risk:** Low. **When:** immediately (Phase 0 cleanup).

---

## Delete-after-slice

### D1. Flutter desktop shell + Flutter packaging + GPL `prism_ui` — ~40k+ lines
- **Evidence:** `apps/desktop/lib/**` (~20.3k non-generated Dart lines incl. 16k UI; `payloads.g.dart` 17.4k; generated proto ~2.5k), `apps/desktop/test/**` (~3.9k), `apps/desktop/plugins/prism_ui` submodule (`.gitmodules:1-4`, GPL-3.0-only per `LICENSING.md`), Flutter branches in `gate.sh:250-257,429-432`, `scripts/desktop.sh`, `scripts/package-desktop.sh`, `scripts/package-windows.ps1`, `scripts/install-desktop.sh`, `scripts/check-desktop-daemon.*`, `scripts/check-library-desktop.sh`; `apps/desktop/lib/src/ui/*` all import `prism_ui`.
- **Why:** Old GPL Flutter client replaced by Avalonia in Phase 5; roadmap explicitly forbids porting it.
- **Depends:** `README.md` assets/brand, release scripts (`release.sh`, `render-rl-icon.py`), packaging docs, gate desktop checks, `check-gui-payloads.sh`.
- **Safe deletion conditions:** Avalonia desktop parity slice landed; remove Flutter gate/package/install branches, move app icon assets if still needed, rewrite `LICENSING.md`/`THIRD-PARTY.md` to MPL-2.0, remove submodule; run new Avalonia headless/daemon tests + packaging smoke.
- **Risk:** High (release/packaging/licensing). **When:** Phase 5 (after Avalonia slice).

### D2. Flutter generated payload artifacts + generator (`Re.PayloadGen` / custom `payload-schemas.json`) — ~27k generated + ~700 generator
- **Evidence:** `apps/desktop/lib/src/domain/payloads.g.dart` (~17.4k lines), `protocol/payload-schemas.json` (~8.7k lines, custom root-property schema with `generatedBy: tools/Re.PayloadGen`, `schemaVersion: 2`), `tools/Re.PayloadGen/Program.cs` (~707 lines), `scripts/check-gui-payloads.sh:21-107` (requires sibling `rook-modules`/`rook-games` and `bin/Debug/net10.0`), `gate.sh:248`.
- **Overlap:** `tools/Re.ContractGen` already provides `ContractSchema` (`schemaVersion: 1`, `ContractSchema.cs:63`) and deterministic Dart/C#/WIT generators; it is wired only to its test project, not to build/gate. Two Dart emitters/schema formats coexist.
- **Depends:** Flutter `domain/payloads.g.dart` imports in ~10 UI/state files and `typedCommandPayload` (`state/command_data.dart:40-54`); `check-gui-payloads.sh`/gate; `apps/desktop/test/payload_contract_test.dart`; docs `gui-contract.md:124-126`.
- **Safe deletion conditions:** Avalonia/C# client no longer consumes Dart payloads; either replace with `Re.ContractGen` schema-IR output or delete Dart artifacts with the Flutter shell; remove gate step and script; update docs/known-gaps/workspace roadmap. Add contract generation test for the chosen single emitter.
- **Risk:** High (gate + cross-repo generator inputs). **When:** Phase 5, with `Re.ContractGen` unification in Stage 3/Phase 3.

### D3. Flutter hand-written models + fake backend runtime fallback — ~2.5k LOC
- **Hand models:** `apps/desktop/lib/src/domain/overview.dart` (545 lines; `Overview`, `Account`, `Game`, `Instance`, etc.) duplicates generated `LauncherOverview` (`payloads.g.dart:212-213,7349`); `domain/library.dart` (485 lines; `LocalLibrary`, `LocalLibraryGame`, `LocalLibraryDetail`) duplicates generated `LibraryEntryList`/`LibraryEntryDetail` (`payloads.g.dart:270-273`); `domain/recipe_plan.dart` and `domain/appearance.dart` are additional hand decoders. Used at `backend/grpc_launcher_gateway.dart:172`, `state/launcher_controller.dart:132,303`, `ui/mods_panel.dart:878`.
- **Fake fallback:** `apps/desktop/lib/src/backend/fake_launcher_gateway.dart` (~1397 lines second product implementation; unknown commands return success), `test/support/demo_launcher_gateway.dart`; `backend_resolver.dart:20-46` silently returns `FakeLauncherGateway` when daemon handshake fails unless `RL_REQUIRE_DAEMON=true` (packaged builds set it via `scripts/desktop.sh:161`, `package-desktop.sh:27`, `package-windows.ps1:183`).
- **Depends:** all Flutter pages/tests (`widget_test.dart`, `library_unified_test.dart`, `fake_launcher_gateway_test.dart`, etc.).
- **Safe deletion conditions:** delete hand models with Flutter shell (or switch to generated models first); move fake/demo to test-only and remove packaged fallback; tests should assert missing daemon fails loudly. Risk medium (many tests). **When:** Phase 5.

### D4. Passive CLI/read-model duplicate stack — ~2.5–3k LOC
- **Evidence:**
  - `src/Re.Cli.App/Program.cs:36-105` ad-hoc pre-scans/fast paths (bootstrap scan, `--version`, completion fast path, passive help/library/status/module routes).
  - `src/Re.Cli.App/PassiveCliRead.cs` (486 lines): `Matches`/`Matches*` allowlists (lines 25-134), duplicated `Positionals`/`ValueOptions` parser (lines 19-190), `EmptyStore` (lines 442-480), manual module inventory routing/presentation (lines 296-380).
  - `src/Re.Cli.App/PassiveLibraryRead.cs` (725 lines): duplicate `LibraryListInput`/`LibraryShowInput`/`[Command]` declarations (lines 239-460), duplicate `EmptyStore` (136-155), duplicate presentation/stale/unknown (600-725).
  - `src/Re.Cli.App/CommandSurfaceReadModel.cs` (656 lines): reconstructs Respect contributions/app from snapshot (475-560), duplicate `ApplicationOptions` theme/renderer (525-548), duplicate `Groups` synthesis (595-650).
  - `src/Re.Cli.App/PlatformStatusReadModel.cs` (524 lines): duplicate snapshot store/validation/age (45-300), source (315-345), publisher (460-524).
  - `src/Re.Cli.App/CommandSurfaceReadModelCapture.cs` (~110), `PlatformStatusReadModelCapture.cs` (~230), `PlatformStatusReadModelPlugin.cs` (~136), `CompletionQueryFastPath.cs` (~130), `Completion/CompletionCache.cs` (~244) add further duplicate command/result paths.
  - Active counterparts: `src/Re.Cli/ReCliApplication.cs`, `src/Re.Cli/RespectAdapter.cs`, `src/Re.Modules/Management/ModuleManagementPlugin.cs`, `src/Re.Cli/Commands/PlatformStatusCommand.cs`, active library module in external `rook-modules/Re.Module.Library`.
- **Depends:** `scripts/check-passive-zero-work.sh`, `scripts/bench-passive-cli.py`, tests `PassiveCliReadTests.cs`, `PassiveLibraryReadTests.cs`, `PassiveCommandSurfaceTests.cs`, `PlatformStatusReadModelTests.cs`, `CompletionQueryTests.cs`, `CompletionCacheTests.cs`, gate smoke, packaged snapshot seed.
- **Deletion conditions:** `Re.LauncherHost`/shared static descriptor snapshot + read-model projections from `Re.LauncherHost` land; bind snapshots to scope/version/trust/generation with shared compatibility validator; dynamic-command policy encoded; parity tests (active-vs-passive help, status, library, module inventory) + zero-work sentinel + passive benchmarks green; then delete duplicate declarations/parsers/stores/capture helpers.
- **Risk:** Medium (large test surface, budgets/sentinel). **When:** Phase 0/2.

### D5. `LegacyRootImport` old-root migration surface — ~1.6k LOC
- **Evidence:** `src/Re.Platform.Local/LegacyRootImport.cs` (1345 lines; `LegacyRootImporter`, `LegacyRootPlan`, `LegacyRootImportResult`, `LegacyRootImportErrorCodes`), `src/Re.Cli.App/LegacyRootImportProductPlugin.cs` (~130; `re.platform/profile.import`, `ProfileImportCommand`), `src/Re.Cli.App/Program.cs:638-640`, `tests/Re.Cli.Tests/LegacyRootImportTests.cs`, public API baseline `tests/Re.Module.Sdk.Tests/PublicApi.Re.Platform.Local.txt:64-98`, docs `docs/install.md:92,162`.
- **Why:** Explicit migration of old launcher roots; roadmap deletion register lists “old roots” for coordinated Stage 3 cut (no automatic migration/old-root compatibility). It is not dead today (documented, tested, public API), but is legacy-only surface.
- **Depends:** docs/install, public API baseline, tests, `ProductStoreRestore` staging path.
- **Safe deletion conditions:** Stage 3 policy confirms no explicit legacy-root import feature; remove plugin registration, `LegacyRootImport.cs`, tests, docs section, regen `PublicApi.Re.Platform.Local.txt`; add refusal/migration-policy doc test; verify install/backup docs.
- **Risk:** Medium (public API/docs/tests). **When:** Stage 3 (or needs-design if product wants explicit migration retained).

### D6. `ModuleTestHost` + SDK testing bundle — ~1.2k LOC
- **Evidence:** `src/Re.Module.Testing/ModuleTestHost.cs` (1187 lines; second host/composition implementation incl. `TestHostInfo`, account/share/content fixtures); `src/Re.Module.Testing/Re.Module.Testing.csproj:14-23` references `Re.Cli`, `Re.Cli.UiKit`, `Re.Product`, `Re.Host`, `Re.Application`, `Re.Kernel`, `Re.Platform.Local`, `Re.Module.Sdk`; tests depend heavily (`Re.Module.Testing.Tests/*`, `Re.Sample.Game.Tests/ModuleTests.cs`, `Re.Sharing.Tests/SharingModuleTests.cs`, sample tests).
- **Why:** Sandbox Stage 3 replaces `ModuleTestHost` with generated dispatcher + deterministic test broker and splits `Re.Module.Sdk` into thin guest authoring package (sandbox roadmap lines 153-158/Stage 3 bullet).
- **Depends:** many module/sample tests; `Re.Module.Sdk` package bundle; API baseline `PublicApi.*.txt`.
- **Safe deletion conditions:** generated test broker/generated dispatcher landed and all module tests migrated; update template `ModuleTemplate.cs` generated test references; regen baselines; risk high due broad test migration. **When:** Stage 3.

### D7. Legacy isolated worker / self-hosted process protocol — ~700 LOC
- **Evidence:** `src/Re.Cli/ReCliApplication.cs:51,68-69,123,191-240` (`IsolatedWorkerName`, `CreateIsolatedWorker`, `ProcessInvocationTargets`); `src/Re.Cli/WorkerPrompt.cs` (~200 lines, `RL_MODULE_WORKER_INTERACTIVE`); `src/Re.Cli/ReCliApplication` + `RespectAdapter` worker path; `src/Re.Cli.App/Program.cs:105-106,730-756,1214-1260` (`RL_MODULE_WORKER`, `CreateIsolatedInvoker`, `WorkerStart`); `src/Re.Modules/ModuleManifest.cs:268-288,484-487` (`ModuleExecution.Isolated`, `IsKnown`); `LauncherModuleLoader.cs:36-37,1231`; `src/Re.Cli/RespectAdapter.cs:611` comment; tests `tests/Re.Cli.Tests/IsolatedCommandTests.cs`, `WorkerPromptTests.cs`, `tests/Re.Module.Sdk.Tests/ModuleExecutionTests.cs`; docs `docs/module-sdk.md:644`, `docs/sandbox-roadmap.md:21,153`, ADR `0008:14`; script `scripts/check-compatibility-matrix.sh:108`.
- **Why:** ADR 0008 declares `execution: isolated`, `ModuleExecution.Isolated`, and `RL_MODULE_WORKER` self-hosted wrapper legacy with same user rights (not sandbox); Stage 3 explicitly removes `ModuleExecution.Isolated` and self-hosted worker protocol. New confined path is separate (`Re.Sandbox.Worker`, `SandboxExecutor`, broker session).
- **Depends:** module tests, compatibility matrix script, opt-in isolated modules (official modules currently none declare execution), docs.
- **Safe deletion conditions:** Stage 3 cut removes `ModuleExecution.Isolated` from contracts/manifests, deletes worker env/protocol paths and worker tests; replace with refusal tests (`module execution isolated refused`), update compatibility matrix/docs, verify no `RL_MODULE_WORKER` references remain.
- **Risk:** Medium/High (cross-contract, tests, scripts). **When:** Stage 3 (coordinated breaking cut).

### D8. Legacy loader/signature/schema/package compatibility — ~600 LOC (Cut 3b-owned files; do not touch outside owner)
- **Evidence:**
  - `src/Re.Modules/ModuleTrust.cs:424-565` version 1–5 line-oriented canonical formats alongside v6 JSON descriptor; `ModuleTrust.cs:1030-1180` accepts versions 1–6, pinned trust rules for v4/v5; `ModuleTrust.cs:160-180` revocation-key fallback for backward compatibility; `ModuleVerification.SignedEntryOnly` (`ModuleTrust.cs:33-36`).
  - `src/Re.Modules/ModuleManifest.cs:19-56` `MinimumSchemaVersion=1`..`CurrentSchemaVersion=4`, `PackageFormat` default comment “existing manifests remain parseable until coordinated Stage 3 cut”; `130-140` signature version 1–5 docs; `166-194` legacy `After`/`AfterOptional` → `Requires` normalization; `343-410` `ModuleCompatibility` accepts schema 1–4, package format, signature 1–6; `268-288` `ModuleExecution.Isolated`.
  - `src/Re.Modules/ModuleRegistry.cs:150,362` registry schema range min 1–current.
  - Shell signing/check scripts duplicate v5 canonical text (sandbox roadmap Stage 3 inventory).
- **Depends:** all 29 official manifests still schema 1/3 with `minHostApi:4`; Cut 3b uncommitted worktree files (`ModuleManifest.cs`, `ModuleTrust.cs`, `ModulePackageInspector`/pack, schema/tests/docs) must land first; `ModuleSignatureVersionTests.cs`, `ModuleManifestValidationTests.cs`, `ModuleSchemaCommandTests.cs`; compatibility matrix script; external module packages.
- **Safe deletion conditions:** coordinated Stage 3 cut: manifest schema 5/package format 2/signature v6 exact, regenerate/refuse all legacy manifests/signatures/registries; compare/verify all previously bound fields in single canonical emitter; update compatibility matrix/docs/locks and run owning gate. Do not edit Cut 3b files from another slice.
- **Risk:** High (security/trust contract). **When:** Stage 3 / Cut 3b owner.

### D9. Duplicate read-model store/validator/age helpers + missing shared compatibility — ~500 LOC
- **Evidence:**
  - `src/Re.Cli.App/CommandSurfaceReadModel.cs:59-300`: store + `TryRead` + `Validate` + `Write` (comment claims compatibility check at 107-110, code validates shape only).
  - `src/Re.Cli.App/PlatformStatusReadModel.cs:45-300`: same TryRead/Validate/Write/Age/IsStale/FormatAge; `PlatformStatusReadModelSource.Create:315-345` does **not** check scope/validation context; `PlatformStatusReadModelStore.Validate:157-240` checks shape only.
  - `src/Re.Product/LibraryReadModel.cs:112-350,470-568`: own `ScopeFor`, `TryRead`, `Validate`, `Write`/temp logic, `Age`/`IsStale`/`FormatAge`, `ReadBoundedBytes`; `PassiveLibraryReadSource.Create:172-204` checks only scope/staleness.
  - `src/Re.Modules/ModuleInventoryReadModel.cs:68-260`: only store that binds `CatalogGeneration` to `ModuleCatalogStore` (lines 111-156); bundle fallback uses `HasCatalogState`.
  - `src/Re.Cli.App/ProductSettingsReadModel.cs:1-80`: fourth small JSON store with own path/schema/read/write.
  - `src/Re.Cli.App/PassiveCliRead.TryRunHelpAsync:72-98`: reads command-surface snapshot/bundle with no scope/version/trust/generation check despite relay comment at `CommandSurfaceReadModel.cs:107-110`.
- **Depends:** tests `PassiveCommandSurfaceTests.cs`, `PlatformStatusReadModelTests.cs`, `PassiveLibraryReadTests.cs`, `ModuleInventory` tests, `PassiveCliReadTests.cs`; zero-work sentinel.
- **Safe deletion conditions:** add one shared compatibility contract/validator (`scope`, product version, module-contract version, trust mode, catalog generation, bundle-only-when-no-catalog-state) and shared bounded atomic read/write/age helpers; add mismatch/stale/cross-scope tests; delete bespoke copies; bind command-surface snapshot to catalog generation (see `CommandSurfaceReadModelCapture.cs:35,62-83`: `Create` calls `ReCliApplication.Surface(host)` again, and `Publish` maintains its own generation counter; daemon reload `Program.cs:1108-1109` publishes catalog+inventory only, not command surface).
- **Risk:** Medium (cache invalidation/security of read models). **When:** Phase 0 static-projection hardening, then Phase 2.

### D10. Duplicate presentation/result paths — ~450 LOC
- **`RespectAdapter.cs:315-367` vs `374-444` (~70):** `RenderResultAsync` and `RenderPassiveResultAsync` duplicate machine envelope/payloadType/schemaVersion wrapping and text switch (`FetchRenderer`/`RichRenderer`/`Fallback`); `CommandEnvelope` heuristics reconstruct diagnostics from English fields (`351-365`) and parse prose `Next` into argv (`452-479`). Depends `PassiveCliRead.cs:300-350` (module inventory direct path) and active commands; replace with unified presenter + Respect 1.1 structured envelope/diagnostics. Risk medium; Phase 0/3.
- **`ModuleInventoryPresentation.cs:11-380` vs `ModuleManagementOperations.cs:420-780` (~380):** duplicate list/show/audit field+presentation+payload construction for `ModuleListView`/`ModuleShowView`/`ModuleAuditView`; active plugin declares payload records at `ModuleManagementPlugin.cs:74-108,707-745`; passive uses presentation at `PassiveCliRead.cs:309-318`. Conditions: active commands render from `ModuleInventorySnapshot` projection or share one presenter; parity tests for text/JSON/health/details. Risk medium; Phase 0/2.
- **`PlatformStatusReadModelPlugin.cs:45-130` (~90) & `PassiveLibraryPresentation` `PassiveLibraryRead.cs:600-700` (~100):** separate unknown/stale wrappers duplicate field/section ordering; passive status delegates to active `PlatformStatusCommand` (`PlatformStatusReadModelPlugin.cs:55`), so formatting is partly shared — keep delegation, consolidate stale/unknown presenter. Risk low-medium; Phase 0/2.

### D11. Legacy contract compatibility fields/callbacks/type forwards — ~400 LOC
- **Evidence:** `src/Re.Module.Contracts/Accounts/ProviderContracts.cs:65-123` legacy `AccountChallengePresenter` callback + old `AccountLoginRequest` constructor mapping `"browser"`; `PublicApi.Re.Module.Contracts.txt:66,167`; `src/Re.Accounts/TypeForwards.cs` forwards it. `src/Re.Product/TypeForwards.cs` (~200 lines, forwards all moved product/account/share/presentation/command types); `src/Re.Application/TypeForwards.cs`; `src/Re.Module.Sdk/TypeForwards.cs:1-15`; `src/Re.Module.Contracts/Product/GameStatus.cs:150-155`, `LauncherContract.cs:110-111,204-209`, `SharingContracts.cs:244-270`, `GameTargets.cs:176,264-265` legacy scalar fields/fallbacks; `src/Re.Cli/Commands/Product/DoctorCommand.cs:27-42` legacy `healthy`/`truncated`/`diagnostics` root fields.
- **Why:** Source-compatibility shims for previous assembly layout/contract shapes; new builds resolve directly from contracts (`Re.Product/TypeForwards.cs:3-5`).
- **Depends:** public API baselines (`tests/Re.Module.Sdk.Tests/PublicApi.*.txt`, `BundledContractApiTests.cs`), external modules compiled against old shapes, contract tests.
- **Safe deletion conditions:** Phase 3/Stage 3 contract cleanup with explicit breaking-cut manifest/docs; remove shims/fields, regenerate baselines via script (not hand-edit), migrate official modules, add contract tests/refusal tests. Risk medium-high (public API). **When:** Phase 3 / Stage 3.

### D12. Hardcoded group/root/help metadata — ~250 LOC
- **Evidence:** `CommandSurfaceReadModel.cs:489-547,595-650` (`Groups`/`Rank` copy of `ReCliApplication.Groups` at `ReCliApplication.cs:482-550`); `Program.cs:742-761,845-868` (`ApplicationOptions` help theme + `PlatformGroups()` 20 hardcoded groups); `PlatformCommandRoots.cs:9-39` 22 hardcoded root-only names; `LauncherGuide.cs:15-179` `Group` enum, `GroupOf` switch of 20+ names, hardcoded captions (`status`, `overview`, `library`), group ordering.
- **Depends:** `LauncherGuideTests.cs`, `PlatformCommandRootsTests.cs`, `PassiveCommandSurfaceTests.cs`, help snapshot seed/budgets.
- **Safe deletion conditions:** move group/order/platform-root metadata onto descriptor metadata or one shared synthesis helper; static snapshot derives from same helper; preserve root/group help parity tests and `--help` budget/zero-work; remove hardcoded arrays/switches. Risk low-medium; Phase 0/2.

---

## Needs-design

### N1. Rust `rookd` gRPC edge + Dart generated proto/gateway + double protocol — ~5–6k lines
- **Evidence:** `daemon/src/main.rs` (674 lines), `daemon/src/backend.rs` (855 lines), `daemon/src/rook_launcher.rs` (~13 KB), `daemon/src/tests.rs` (~32 KB); `protocol/rook/v1/launcher.proto` (string-encoded `payload_json`/`data_json` lines 69-85, `schema_version` line 53); generated `apps/desktop/lib/src/protocol/rook/v1/launcher.pb*.dart` (~2.5k lines); `apps/desktop/lib/src/backend/grpc_launcher_gateway.dart:110,169`; `daemon/src/backend.rs:383,697-745` re-encodes payload/data JSON, drops diagnostic details / timestamps behavior described in roadmap.
- **Why:** Decision needed (Phase 4): keep a language-neutral wire by moving gRPC server into C# daemon, or retire Rust edge once Avalonia uses a direct C# daemon client. Double protocol/stringified payloads are known duplication.
- **Depends:** Flutter client until Phase 5; `scripts/check-desktop-daemon.*`, packaging `rookd` binary, protocol/contract tests, `docs/gui-contract.md`, daemon token/endpoint docs.
- **Conditions:** ADR decision + Avalonia C# client path landed; then remove Rust crate/proto/Dart generated files together; add single-protocol C# client contract tests (prompt/cancel/stream/replay/token) and packaging checks.
- **Risk:** High. **Phase:** Phase 4/5.

### N2. Presentation types in module contracts + UiKit bundled in SDK — public API/package design
- **Evidence:** `src/Re.Module.Contracts/Product/ProductContracts.cs:69-140` (`ProductCommandResult` flat Fields + optional Payload + `RichProductResult` with `PresentationView`), `ProductPresentation.cs:24-46`, `FetchPresentation.cs:16-230` (`FetchView`, `FetchProductResult`, `IFetchPresentable`, `IFetchPresentable`); `src/Re.Product/TypeForwards.cs:86-190` forwards them; `src/Re.Module.Sdk/Re.Module.Sdk.csproj:11-37,39` declares package bundles product/account/application/host/UI/CLI projects and packages (`SkiaSharp`, `Spectre.Console`, etc.) for a 15-line type-forward assembly; `Re.Module.Testing.csproj:22` references UiKit.
- **Why:** Roadmap Phase 3 removes presentation from module contracts, separates CLI presenters from product results, and Stage 3 splits SDK into thin guest package; currently every module/consumer pulls presentation/UI/host bundle.
- **Depends:** public API baselines (`PublicApi.Re.Module.Contracts.txt`, `.Re.Product.txt`, `.Re.Cli.UiKit.txt`), all official modules/external consumers, `ModuleTestHost`, template generator `ModuleTemplate.cs` package refs, packaging/sdk consumer checks (`check-sdk-template.sh`, `check-sdk-consumer.sh`, `check-architecture.sh`).
- **Conditions:** define surface-neutral application API typed results (Phase 3), move presenters/CLI rendering into `Re.Cli`/client; split SDK package and update templates/docs/baselines; add compatibility/refusal tests. **Risk:** High (public contract/package). **Phase:** Phase 3 / Stage 3.
- **Also note:** `IProductOperations` subtypes `IInstanceOperations`, `IVersionOperations`, `IJavaOperations`, `IModOperations`, `IPackOperations`, `ISnapshotOperations` (`ProductContracts.cs:16-38`) have no implementations in this repo (external modules may implement); verify cross-repo before deleting or consolidating.

### N3. `SandboxBrokerWorkerDispatcher` unwired prototype adapter
- **Evidence:** `src/Re.Cli.App/SandboxBrokerWorkerDispatcher.cs:10-60` (~60 lines) implements `ISandboxWorkerDispatcher` over `SandboxWorkerBridge`; grep across `src/` and `tests/` finds **no instantiation/caller**; `Re.Host/Sandbox/SandboxBrokerSession` and tests use fake dispatchers, `SandboxWorkerBridge` tests directly. `Program.cs` never wires sandbox broker admission (roadmap: admission closed).
- **Why:** Unwired production seam from Stage 2 prototype; either wire in Stage 3/4 or delete until admission opens.
- **Depends on it:** none currently; `Re.Platform.Local/Sandbox/SandboxWorkerBridge.cs` has tests in `SandboxExecutorChannelTests.cs`.
- **Condition:** decide with sandbox owner; if worker admission remains closed through next wave, delete adapter and re-add when wiring; if wiring now, add integration test through broker session/Program composition. **Risk:** Low. **Phase:** Stage 2/3 cleanup.

### N4. `ModuleReleaseInventory` generated/verified by tool/tests only, not enforced by loader
- **Evidence:** `src/Re.Modules/ModuleReleaseInventory.cs:42-92` (`Generate`), `tools/Re.ReleaseInventory/Program.cs:15,36`; loader `LauncherModuleLoader` does not call it (sandbox roadmap Stage 3 inventory explicitly says “generated/verified only by tools/tests, is not enforced by the loader”). Not dead; planned enforcement/extension (runner/policy/dependency fields).
- **Condition:** Stage 3 gate/enforce in loader and bind to update-role/release image; don’t delete as cleanup. **Risk:** High if removed (security release authority). **Phase:** Stage 3.

### N5. `tools/Re.SandboxLab` + `scripts/sandbox-lab.sh` experimental lab (outside solution)
- **Evidence:** `tools/Re.SandboxLab/{Program.cs,Catalog.cs,SortExperiment.cs,Re.SandboxLab.csproj,lab.py}` not in `rook.slnx` (tools folder lists only Completion/ContractGen/ReleaseInventory/SandboxProbe), `scripts/sandbox-lab.sh` builds/executes it; documented in `docs/sandbox-roadmap.md:23` as experiment, not qualified.
- **Condition:** keep if lab evidence still needed; otherwise delete tool/script and update roadmap experiment row. **Risk:** Low. **Phase:** Phase 6 cleanup.

### N6. Known god files / structural duplication (refactor, not pure deletion)
- **Evidence:** `src/Re.Cli.App/ProductUpdateService.cs` (~1534 lines), `src/Re.Modules/Management/ModuleManagementOperations.cs` (~2881 lines), `src/Re.Cli.App/BackupPlanBuilder.cs` (~875), `BackupRestoreService.cs` (~744), `ContentProductPlugin.cs` (~920), `ContentDeploymentOperations.cs` (~550), `src/Re.Cli/RespectAdapter.cs:602-725` per-invocation reflection `BuildInput`/`Type.GetType`/`Activator` binding; `ProductCommandResult` carries flat `Fields` + typed `Payload` + `PresentationView` triple truth (`ProductContracts.cs:69-140`).
- **Why:** Not dead, but expensive to maintain/duplicate; roadmap Phase 1/3 replaces reflection with Respect structured invocation and separates presentation/application layers; split god files during Phases 2–3.
- **Condition:** Respect 1.1 structured invocation/cached binders land; application API typed contracts defined; add parity tests before splitting. **Risk:** Medium. **Phase:** Phase 1–3.

---

## Notes / non-candidates

- `Re.Module.Contracts/Product/GameStatus.cs`, `LauncherContract.cs`, `SharingContracts.cs`, `DoctorCommand.cs` legacy fields are additive compatibility; keep until Phase 3/Stage 3 contract cut with baseline regeneration.
- Do **not** delete `ModuleReleaseInventory`, `Re.ContractGen`, `Re.Sandbox.Worker`/`SandboxExecutor`/`SandboxBrokerSession`, or `Re.Cli.UiKit` public APIs (`Pixels`, `Procedural`, `Ui`, `FetchRenderer`, etc.) without cross-repo/external consumer audit; `Pixels`/`Procedural` and `Ui` are exercised by tests and are public package surface (`PublicApi.Re.Cli.UiKit.txt`).
- `ModuleCatalogReadModels.cs` is the only clearly test-only internal source file found; `SandboxBrokerWorkerDispatcher.cs` is the only clearly unreferenced internal class.
- Read-model compatibility gap is not just duplication: `CommandSurfaceReadModelStore.TryRead` (`CommandSurfaceReadModel.cs:107-154`) says “compatible with the build” but validates shape only; `PlatformStatusReadModelSource.Create:315-345` and `PassiveLibraryReadSource.Create:172-204` skip version/trust/generation/context checks; `PassiveCliRead.TryRunHelpAsync:86-95` serves snapshots without checking; only `ModuleInventoryReadModelStore.TryRead:111-156` binds generation. Add mismatch/stale/cross-scope tests before deleting duplicate validators.
- No edits made; Cut 3b-owned uncommitted files were only read for evidence.