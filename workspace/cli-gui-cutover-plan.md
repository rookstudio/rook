# CLI, daemon and desktop hard-cutover plan

Status: execution plan (proposed, supersedes the phase ordering in `cli-gui-roadmap.md` where they differ) · Owner: rook · Read next: [cli-gui-roadmap.md](cli-gui-roadmap.md), [gui-api-design-proposal.md](gui-api-design-proposal.md), [deadweight-audit.md](deadweight-audit.md), [sandbox-roadmap.md](../docs/sandbox-roadmap.md), [gui-contract.md](../docs/gui-contract.md)

This plan turns the current working CLI/GUI/sandbox proof into the target architecture with deletion as a first-class step in every slice. It does not preserve layers because they already exist. It keeps only invariants that protect the product: surface-neutral application behaviour, exact machine boundaries, module-declared extension, no secrets crossing, fail-closed sandbox placement and one operation ledger.

## 1. Decisions that supersede the current phase roadmap

The phase plan in `cli-gui-roadmap.md` is directionally right but still too incremental in six places:

1. **It keeps the active-composition snapshot as a long-lived phase artefact.** Phase 0/2 hardens `CommandSurfaceReadModel`/`PlatformStatusReadModel`/`PassiveLibraryRead` snapshots while Stage 3 will replace their content source with generated descriptors (`sandbox-roadmap.md:136-166`, `docs/adr/0003-generated-contract-and-descriptors.md`). Clean cut: keep only the shared compatibility/store/router machinery; mark the active-capture snapshot source as one temporary seam (`ActiveCompositionCapture`, owner CliHost, removed in Slice E). Do not add captured fields, bespoke validators or new snapshot formats before the Stage 3 cut.
2. **It splits result cleanup before the module-facing contract cut.** `Re.Module.Contracts` is a public, version-checked package (`src/Re.Module.Contracts/ModuleContracts.cs:21` pins contract 4; the loader refuses other contract versions before constructing module types). Removing presentation/CLI result types from that package before Stage 3 would leave contract 4 with a moving type surface that old packages can still load. Clean cut: host/CLI-local result and envelope cleanup lands in Slice B1; module/SDK presentation removal lands atomically in the Stage 3 breaking train (Slice E), together with generated operation handlers and package format 2 refusal.
3. **It keeps argv RPCs for "CLI parity/raw tools" and keeps the Rust `rookd` edge as an open option.** Phase 4 keeps `RunCommand`/`StartCommand` and defers Rust retirement behind a "language-neutral wire" question. Clean cut: the daemon speaks one typed C# API transport (`Re.Daemon.Client`); there is no argv RPC in the target daemon. CLI argv exists only in the local `rl` adapter. No language-neutral wire is required by any shipping client, so `rookd`, gRPC and proto are deleted, not retained as a second edge.
4. **It puts Avalonia after Stage 3 while Stage 3's exit gate names the desktop.** The current Flutter shell and `tools/Re.PayloadGen` reflect legacy `[Payload]`/`[Command]` declarations and the custom `protocol/payload-schemas.json`; they cannot survive the Stage 3 authoring cut without porting them, which the hard stance forbids. Clean cut: Avalonia vertical slices start as soon as API v0 and the typed daemon transport exist; Flutter, `prism_ui`, `Re.PayloadGen`, payload schemas, Dart proto and Rust `rookd` are deleted at the Stage 3 boundary, and the Stage 3 desktop fixture is proved through Avalonia/`Re.Daemon.Client`, not Flutter.
5. **It leaves key deletions to Phase 6.** The roadmap says deletion is per slice, but its phase list defers most removal. This plan assigns every deletion to the slice that replaces the path; the final cleanup slice only owns residual scripts, tests and gate wiring.
6. **It leaves Respect extension work open-ended.** Wave 1 already added structured invocation and `Diagnostic.Details` in the Respect repo, and `CommandModelJson`/`CompletionSnapshot` are already public (`cli-gui-roadmap.md:299-300`). Rook consumes those, bumps the pin from 1.0.0 (`Directory.Packages.props:17-20`) and does not build a parallel catalog snapshot format. Any further Respect work is limited to measured binder performance or generic diagnostics gaps.

Any slice that only wraps an old path, adds a validator beside an existing one, or preserves an old client through a breaking contract change is rejected under the review rule in `cli-gui-roadmap.md`.

## 2. Target architecture (end to end)

### 2.1 Assembly ownership and dependency direction

Public module surface (packable, cross-repo):

| Project | Visibility | Owns | Must not reference |
|---|---|---|---|
| `rook-core` (`Re.Abi`, `Re.Contracts.Commands`, `Re.Contracts.Games`, `Re.Vocab.Core`, `Re.Kernel.Contracts`) | public contracts | ABI, command vocabulary, kernel contracts; canonical contract version/constants and generated schema-IR contract types (Stage 3 co-owned here per `sandbox-roadmap.md:187-189`) | `rook` |
| `Re.Module.Contracts` (Apache-2.0) | public module package | module-facing capability seams (`IGameStatus`, `IContentGame`, `IAccountProvider`, `IShareGame`, ...), generated operation contract types/schemas, canonical diagnostic/next-action records | host runtime, CLI, UI, presentation, `Re.Product` presentation types |
| `Re.Module.Sdk` | public thin guest authoring package | contracts + analyzers/devkit support only after Stage 3 (`sandbox-roadmap.md:151-160`) | host/kernel/application/UI/SQLite/Skia/Spectre/runtime implementations |

Internal launcher assemblies (not packed as third-party module contracts):

| Project | Visibility | Owns | Must not reference |
|---|---|---|---|
| `Re.Product` | internal contracts assembly | `Re.Product.Api` (versioned app/GUI API DTOs, queries, commands, plans, consent, errors, diagnostics, operation events, prompts), shared domain DTOs, settings/local identity/library/sharing contracts; no presentation helpers, no argv views | CLI, UiKit, Host, Kernel, Application, LauncherHost, Daemon |
| `Re.Kernel` | internal | neutral effects/journal/capabilities/content/process; domain-neutral | game words, CLI/GUI/transport |
| `Re.Platform.Local` | internal | paths, SQLite store, jobs, local secrets, sandbox helper bridge | presentation/transport |
| `Re.Host` | internal | extension-point broker/policy/trust/sandbox host seams | CLI/GUI/transport |
| `Re.Modules` | internal | catalog descriptors/trust/inspector/loader, immutable catalog generations, read-model projections, typed module management service, generated operation registry | CLI/argv/presentation, Game names |
| `Re.Application` | internal | domain workflows and `Re.Application.Api` implementations (`IApplicationApi` over registries/workflows), operation coordinator, effect planner/consent, state hub, error mapping, settings service, game-status projection | CLI, UiKit, Respect, Daemon transport, presentation, host composition |
| `Re.LauncherHost` | internal composition/runtime library | one composition root: bootstrap/global options, passive reader/router over read-model store, active composition, lifecycle/ledger, catalog/read-model publication, `IApplicationApi` runtime, generation reload/drain, module operation registry, prompt/progress bridge, sandbox broker wiring | `Re.Cli`, `Re.Cli.UiKit`, `Re.Cli.App`, `Re.Daemon`, Avalonia |
| `Re.Daemon.Protocol` | internal | versioned wire DTOs/framing/source-gen JSON context for daemon IPC; references `Re.Product` only | host/application/kernel/CLI |
| `Re.Daemon` | internal | daemon server: endpoint/token/startup lock, single-process host lifecycle, serve `IApplicationApi`, operation subscriptions/replay, daemon control, reload drain, scheduled updates | CLI/GUI, Flutter/Rust |
| `Re.Daemon.Client` | internal library | `IApplicationApi` proxy over `Re.Daemon.Protocol` + daemon control; used by desktop and CLI attach/debug | host composition, server, `Re.LauncherHost` |
| `Re.Cli.UiKit` | internal terminal library | Spectre primitives/renderers/theme only; referenced by CLI presenters/tests | public module packages, desktop, daemon |

Adapters:

| Project | Shape |
|---|---|
| `Re.Cli` | Respect 1.1 descriptors built from static catalog descriptors, argv binding, typed presenters, CLI control commands (one-shot and `daemon` control); no product behaviour, no second parser, no field-label scraping |
| `Re.Cli.App` (`rl` executable) | thin entrypoint: `LauncherHost` one-shot or `daemon run` (`Re.Daemon` + `LauncherHost` generation factory); references `Re.Cli`, `Re.LauncherHost`, `Re.Daemon`, `Re.Cli.UiKit` |
| `apps/desktop/Rook.Desktop.Core` | net10, no Avalonia: viewmodels/services, query cache keyed by state revision/catalog generation, operation coordinator, prompt/consent/preflight coordinator, error presenter, pagination; talks only to `IApplicationApi` (daemon proxy or in-process test host) |
| `apps/desktop/Rook.Desktop.App` | Avalonia 12, net10, CommunityToolkit.Mvvm, compiled bindings, DI: views/theme/shell/native dialogs; packaged builds never fall back to a fake backend |
| MCP surface | thin Respect MCP adapter over the same generated operation descriptors/application API; no separate command logic, no argv converter as primary path (structured invocation already added in Respect) |

There is no `Re.Application.Contracts` project: `Re.Product` is the single internal platform-contract assembly and the desktop/daemon client reference it directly. There is no new host executable: `rl` hosts both one-shot CLI and `rl daemon run`, so packaging ships one launcher binary plus native helpers.

### 2.2 One application core and `Re.LauncherHost`

`Re.LauncherHost` is the only composition root. It exposes a narrow internal surface to adapters (via `InternalsVisibleTo` for `rl`/`Re.Daemon`/tests, or minimal public types in an internal library):

- `LauncherHost.Create(LauncherHostOptions)` and `RunAsync(args)` for one-shot CLI: resolves passive requests first (no product.db/jobs/vault/PluginHost/module code), otherwise builds one active generation and hands the built surface to `Re.Cli`.
- `LauncherHost.CreateGenerationAsync()` for daemon generations: builds services/workflows/registries/module plugins once, returns an `ApplicationRuntime` containing `IApplicationApi`, module operation registry bound to the catalog generation, `OperationSessionHost` + `OperationEventHub` + one durable `IOperationLedger`, and a reload/drain handle.
- `PassiveHost` + one `StaticReadModelStore`: validates every snapshot with the single shared compatibility contract (scope, product version, module contract version, trust mode, catalog generation; bundle seed only when no catalog state exists) and serves help/completion/module inventory/status/library reads without active composition. Dynamic roots recorded as observed fall back to the active path; the snapshot stays static until Slice E.
- One surface build: the Respect application and the stored command-surface snapshot are derived from the same built surface and same catalog generation (`ReCliApplication.CreateWithSurface` direction from the hardening slice), never built twice.
- Catalog/read-model publication: active startup and daemon reload publish catalog generation, module inventory and derived snapshots atomically; readers pin generations. Daemon generation publishes the complete descriptor catalog; platform command-surface content is published by the host surface projection so reload never leaves stale CLI snapshots.

`Re.Application` owns all behaviour. Platform workflows already exist there (`LaunchWorkflow`, `ContentUpdateWorkflow`, `ContentPackWorkflow`, `GameUpdateWorkflow`, reconciliation, captures, saving, doctor, play stats), and the cut moves the remaining CLI-hosted services into it: `ProductSettingsService.cs` (226 lines, currently in `Re.Cli.App`), `GameStatusProjection` (currently in `Re.Cli/Commands/PlatformStatusCommand.cs`, used by `OverviewProductPlugin.cs:30`), and module management typed operations out of `ModuleManagementOperations.cs` (2,881 lines).

### 2.3 Typed result/error/diagnostic contract

One canonical record set is used end-to-end (application API, operations, daemon wire, CLI presenter input); JSON appears only at outer boundaries:

- `ApiDiagnostic` (or the single extended `OperationDiagnostic`; no second diagnostic type): `Code`, `Severity`, `Message`, optional `Hint`, optional JSON-safe `Details` (redacted recursively), optional `Path` for schema field validation, optional typed `Actions`.
- `NextAction`: typed intent (`Kind`, `Subject`, `OperationId`, `Parameters`), never prose and never argv. CLI presenters may render an argv hint from descriptors; machines branch on codes/tokens/actions.
- `ApiError`: stable `Code` preserved from existing domain exception codes (no collapse to `command.failed`), `Message`, structured non-secret `Details`, optional `Diagnostics`. In-process calls throw `ApiException`; domain outcomes such as "plan cannot apply" or "verify found drift" remain typed normal results.
- `OperationDiagnostic` in `Re.Module.Contracts/Application/OperationModels.cs` is extended/reconciled to the same shape; `ProductError.Next` prose, `ProductCommandResult.Fields`, `ProductCommandResult.Error` duplication, `DaemonCommandDiagnostic` and `CommandEnvelope` normalization are deleted. Respect 1.1 `Diagnostic.Details` carries details in the CLI envelope.
- CLI machine contract (`--json`) is the Respect 1.1 envelope: `contractVersion`, `status`, `exitCode`, `data` (typed payload/result), `nextCommands`, `diagnostics` with `details`. Terminal text is produced by CLI presenters from typed results, not serialized as `fields` in machine data. Exit codes remain the documented table in `docs/cli.md:80-87` (`0` success, `1` failure/refusal, `2` usage) via one mapping from operation status/error kind. The contract is versioned and tested by golden envelope/exit-code tests; `docs/gui-contract.md` is rewritten for it.

### 2.4 Static descriptor/catalog pipeline and module/sandbox boundary

One pipeline, owned jointly with the sandbox Stage 3 cut:

```
build-time declarations / closed schema IR
  -> canonical JSON descriptor + schema digest + generated C#/WIT handlers/clients/fixtures
  -> signed package format 2 / manifest schema 5 / signature v6 (single cut)
  -> bounded data-only inspector -> immutable catalog generation (atomic pointer swap)
  -> derived host-owned read models:
       command surface (routes/help/group/order/flags/output schema)
       completion snapshot
       module inventory/audit/schema + generic module operation catalog/schemas
       status/library observations (origin/scope/generation/age)
  -> passive CLI reader (never product.db/jobs/vault/PluginHost/module code)
  -> module operation invocation: host validates input/output against schema IR,
     enforces declared effects/consent, dispatches release-member in-process or guest via broker/worker
```

Rules:

- **One canonical emitter.** Stage 3 replaces hand-built canonical JSON (`ModuleSignaturePayload.JsonDescriptorText` and its hardcoded package format, `cli-gui-roadmap.md` gap 6) with the same canonical descriptor/schema emitter shared by `tools/Re.ContractGen`, signing and descriptor digests. Groups/order/root metadata come from descriptor metadata with one shared synthesis helper; `CommandSurfaceReadModel.Groups`, `LauncherGuide`, `PlatformGroups`, `PlatformCommandRoots` and passive allowlists are deleted.
- **No second descriptor format.** Pre-Stage-3 active-capture snapshots are a content source behind `StaticDescriptorSource`; Slice E swaps to generated descriptors and deletes the active-capture source and runtime reflection declaration scanner. Do not add a new snapshot schema in the meantime; reuse Respect `CommandModelJson`/`CompletionSnapshot` where they fit.
- **Trusted vs sandboxed modules.** A trusted in-process release member must exactly match the protected release inventory (release id, RID, module id/version, descriptor digest, file tree, entry, dependencies, runner/policy versions); inventory is enforced by the loader at Stage 3, not just generated (`sandbox-roadmap.md:148-160`). External packages are guest-only and execute in `Re.Sandbox.Worker` through `Re.Host/Sandbox` broker/approval/ledger with fail-closed `sandbox.unavailable` refusals. Both placements share the same generated handler interface and host input/output validation path; only transport differs. No CLR types, callbacks, live handles or credentials cross the seam.
- **Package mutation is data-only.** Install/update/rollback/verify/registry use the bounded inspector; no module code executes during package mutation or passive reads.
- **Read models are never authority.** Launch/apply/update always validate live state and generation; stale/unknown passive results say so and explicit refresh operations regenerate them. Cursors/snapshots bind catalog generation/digest/scope/trust/contract.

### 2.5 Daemon lifecycle and operations ledger

- One daemon process owns the single operation ledger, recovery, queued/background operations, scheduled updates, module-generation reload/drain and launch/session records. The GUI never starts a ledger or spawns `rl` per action.
- `Re.LauncherHost` runtime owns one `OperationSessionHost` + `OperationEventHub` + durable `IOperationLedger`; `Re.Daemon` exposes `IApplicationApi` queries/commands/plans/consent/operations/prompts/cancel/state subscriptions and daemon control (status/stop/reload/list/attach) over one versioned local IPC protocol. Handshake carries API major/minor, daemon version, module contract version, catalog generation/digest and trust mode; mismatches refuse.
- Non-isolated release-member operations execute in-process in the daemon generation through the same application/operation path; isolated modules execute through the broker/worker only. No child `rl --json` process, no stderr parsing, no stringified payload JSON. Prompts/progress flow through direct host callbacks bridged to operation events; cancel is cooperative; terminal state is durable; replay by monotonic sequence; sequence gaps trigger reattach/resync; disconnect never kills work; only explicit cancel does.
- Transport is one serialization pass over `Re.Daemon.Protocol` (newline-delimited JSON envelopes or one framed JSON message; one codec), typed DTOs with source-generated `JsonSerializerContext`, timestamps stamped once by the host, diagnostics details preserved, operation summary retains fractional progress/stage, endpoint/token path precedence fixed and shared by Linux/Windows. Rust `rookd`, gRPC, `protocol/rook/v1/launcher.proto`, Dart proto and the old command frames are deleted once Avalonia replaces Flutter; no language-neutral wire is built.

### 2.6 GUI/application API and Avalonia shape

`IApplicationApi` (major 1, minor additive) is composed of domain interfaces backed by `Re.Application.Api` implementations: `IOverviewApi`, `IGamesApi`, `IContentApi`, `IAccountsApi`, `IModulesApi`, `IOperationsApi`, `ISettingsApi`, plus typed sharing/library/capture/save/doctor services as each journey needs them. Every snapshot carries `CatalogGeneration`/`StateRevision`; list queries use opaque `PageRequest`/`Page<T>` cursors bound to query + generation and return `query.stale-cursor`/`query.invalid-cursor` with the current generation.

- Effectful operations are plan-first: read-only plan/preview returns `PlanId`, `PlanHash`, `CanApply`, effects, required grants and diagnostics; apply takes `ConsentGrant`; the host re-plans under lock and rejects missing/empty/changed consent (`consent.required`/`consent.plan-mismatch`) before any effect. Existing `--yes`/`Confirmed`/`AllowDownload` booleans stay inside module-facing workflow adapters only.
- Two event streams: operation stream (`OperationProgressEvent`, `OperationLogEvent`, `OperationPromptEvent`, `OperationFinishedEvent` with monotonic per-operation sequence and bounded replay) and state stream (`DomainChangedEvent`, `CatalogChangedEvent`, `ResyncRequiredEvent` with revision/generation and coalescing). Prompt kinds: `Confirm`, `Select`, `Text`, `Secret`, `OpenUrl`, `Show`; answers validate operation id + prompt id; secrets never appear in events/results/logs/history.
- Module-declared operations are descriptor/schema driven: `QueryModuleOperationsAsync`, `GetModuleOperationSchemaAsync`, `InvokeModuleOperationAsync`, `StartModuleOperationAsync`; inputs/outputs use `{ schemaRef, schemaDigest, data }`; host validates schema bounds before/after handler execution and validates preflight plan shape. Generated C# DTOs are used for first-party/official operations; generic schema forms in the desktop are for module-declared operations only.
- Avalonia is a new C# client, not a port: `Rook.Desktop.Core` holds all view model/state logic (no Avalonia types) and talks only to `IApplicationApi`; `Rook.Desktop.App` holds views/theme/native chrome. Platform screens use typed API only; no argv assembly, no `RunCommand`/`StartCommand`, no label parsing, no `lastCommand.hashCode` reloads. Packaged builds have no fake backend; tests inject in-process host or explicit fake proxy. GPL `prism_ui`, Flutter pages and HyPrism code are never ported; desktop becomes MPL-2.0 after GPL removal.

## 3. Delete list

Loc counts are current working-tree line counts; estimates for moved code are marked. "Net delete" accounts for the small replacement host/store files. Deadweight ranks refer to `deadweight-audit.md`.

### 3.1 Immediate deletions / finishes (Slice 0)

| Item | LOC | Action |
|---|---:|---|
| `src/Re.Modules/ModuleCatalogReadModels.cs` + `tests/Re.Modules.Tests/ModuleCatalogReadModelTests.cs` | ~816 + ~300 | Already deleted in working tree (audit S1); keep deleted, finish doc refs (Cut 3b-owned `docs/sandbox-roadmap.md:276` fixes by its owner) |
| Unused `Microsoft.Extensions.Logging.Abstractions` refs in `Re.Module.Contracts.csproj` and `Re.Kernel.csproj` | 2 lines | Already removed in working tree (audit S2) |
| `src/Re.Cli.App/SandboxBrokerWorkerDispatcher.cs` | 57 | Unwired (`deadweight-audit.md` N3; no caller in `src/` or `tests/`). Delete now; re-add only when Stage 4 admission wiring has an integration test |
| Sibling `Re.Module.Library` `LibraryReadModelValidationContext`/`LibraryReadModelPublisher` adapters | ~100 (est.) | Migrate to shared `ReadModelValidationContext`/rules and delete adapters (follow-up from hardening slice) |
| Stale references to deleted passive/host files in `docs/performance.md`, `workspace/performance-roadmap.md`, `workspace/gui-api-design-proposal.md` | small | Update with owning slices, never edit Cut 3b-owned files outside that owner |

### 3.2 Slice-bound deletions (no dumping ground left for later)

| Item | Files / LOC | Owning slice |
|---|---|---:|
| Passive duplicate stack (audit D4/D9/D10/D12) | `Program.cs` 1,377 reduced to thin entry; `PassiveCliRead.cs` 518; `PassiveLibraryRead.cs` 728; `CommandSurfaceReadModel.cs` 669; `CommandSurfaceReadModelCapture.cs` 98; `PlatformStatusReadModel.cs` 547; `PlatformStatusReadModelCapture.cs` 235; `PlatformStatusReadModelPlugin.cs` 132; `CompletionQueryFastPath.cs` 131; `Completion/CompletionCache.cs` 244; `CompletionCachePlugin.cs` 152; `CompletionProfilePaths*.cs` 107; `ProductSettingsReadModel.cs` 80; `LauncherGuide.cs` 179; `PlatformCommandRoots.cs` 38; passive `RespectAdapter` paths. Files total ~3.8k before moving shared store/router; expected net delete ~2.5–3k | S1 |
| Hardcoded group/root/help metadata duplicates | `CommandSurfaceReadModel.Groups` copy of `ReCliApplication.Groups`, `LauncherGuide`, `PlatformGroups`, `PlatformCommandRoots` (~250 per audit D12) | S1 |
| Duplicate result/presentation/envelope paths (audit D10, D11, N2) | `CommandEnvelope.cs` 417 (deleted/heuristics removed); duplicate render/passive paths and reflection binding in `RespectAdapter.cs` (851 trimmed); `ModuleInventoryPresentation.cs` 380 merged/deleted; `ProductPresentation.cs` 53; `FetchPresentation.cs` 230; presentation members in `ProductContracts.cs` 153; `RichProductResult`/`FetchView`/`IFetchPresentable`; legacy `ProductError.Next` prose; `ProductSettingsService` move/delete from CLI (226); `TypeForwards.cs` shims in `Re.Product` 209, `Re.Application`, `Re.Module.Sdk`, `Re.Accounts` (~400 total D11); legacy contract fields/callbacks | S2 (B1 local) + S5 (B2 module-facing) |
| CLI-shaped payload/view records | `LauncherSurfacePayloads.cs` 214; `LauncherCommandCatalog.cs` 37; `AccountListing.cs` 29; `LauncherContract.cs` 578 CLI views trimmed/merged; `SharingPayloads.cs` 169 renamed/merged where reusable; `LauncherNextCommand`/`LauncherPlayView`/`Next`/`NextCommand`/`Steps[].Command`/`ContentResolution.Next`/`ContentApplyResult.Next`/`GameUpdateCheck.ExternalCommand` | S2/S3 |
| Daemon argv session/double protocol (audit N1, D7) | `CommandSessionHost.cs` 1,415; `DaemonProtocol.cs` 256 (replaced by `Re.Daemon.Protocol`); `CommandHistory.cs` 28; `DaemonCommandHistory.cs` 90; `CommandEnvelope.cs` (already S2); old `DaemonServer.cs` 712 / `DaemonGateway.cs` 365 / `DaemonClient.cs` 97 rewritten/moved; `DaemonProductPlugin.cs` 361 argv wrappers trimmed to CLI control presenters; `RunCommand`/`StartCommand` command frames removed once Avalonia lands | S4 + S6 (old command frames/Rust edge removed with Flutter) |
| Rust edge, proto, Dart transport (audit N1) | `daemon/src/*.rs` 2,910 (main 674, backend 855, rook_launcher 418, tests 963); `daemon/` Cargo/manifests; `protocol/rook/v1/launcher.proto` 197; Dart proto 2,556; `grpc_launcher_gateway.dart` 299; Flutter daemon checks/package branches — ~5–6k lines incl. scripts | S6 (delete with Flutter/`Re.Daemon` cutover; no language-neutral wire) |
| Flutter desktop, GPL `prism_ui`, hand models, fake runtime fallback (audit D1/D2/D3) | `apps/desktop/lib/**` 40,281 (includes 17,415 `payloads.g.dart` and 2,556 proto; ~20.3k non-generated); `apps/desktop/test/**` 4,237; `apps/desktop/plugins/prism_ui` submodule (`.gitmodules`); `FakeLauncherGateway` 1,397 + hand `overview.dart`/`library.dart`/other decoders (~2.5k per audit); `tools/Re.PayloadGen/Program.cs` 707; `protocol/payload-schemas.json` 8,765; `scripts/check-gui-payloads.sh`; `scripts/desktop.sh`, `desktop.ps1`, `package-desktop.sh`, `package-windows.ps1`, `install-desktop.sh`, `check-desktop-*.{sh,ps1}`, `check-library-desktop.sh`; `gate.sh:247-257,428-432` Flutter branches | S6 (about 55k+ generated/hand lines plus ~40k shell, excluding `prism_ui` submodule contents) |
| Stage 3 legacy authoring/package surface (audit D5/D6/D7/D8) | `LegacyRootImport.cs` 1,345 + `LegacyRootImportProductPlugin.cs` ~130 + tests (~1.6k); `ModuleTestHost.cs` 1,187 + testing bundle (~1.2k); legacy isolated worker/self-hosted protocol (~700: `ReCliApplication` worker paths, `WorkerPrompt.cs` 198, `Program.cs` worker paths, `ModuleExecution.Isolated`, `RL_MODULE_WORKER`); legacy loader/signature/schema/package compatibility in `ModuleTrust.cs` 1,664 and `ModuleManifest.cs` 761 (~600 legacy paths; Cut 3b owner) | S5 |
| God-file split debt (audit N6) | `ModuleManagementOperations.cs` 2,881; `ProductUpdateService.cs` 1,534; `BackupPlanBuilder.cs` 875; `BackupRestoreService.cs` 744; `ContentProductPlugin.cs` 920; `ContentDeploymentOperations.cs` 550; `PlatformStatusCommand.cs` 492 projection moved | S3/S5 (split by behaviour; presentation deleted) |
| Obsolete tests/scripts (audit S1 + deleted paths) | Passive CLI tests (`PassiveCliReadTests.cs`, `PassiveLibraryReadTests.cs`, `PassiveCommandSurfaceTests.cs`, `PlatformStatusReadModelTests.cs`, `CompletionCacheTests.cs`, `LauncherGuideTests.cs`, `PlatformCommandRootsTests.cs`, presentation tests); test baseline entries for deleted assemblies; desktop/daemon scripts | S1-S7 per slice; final residual in S7 |

Total removals include the audit's ranked mass: Flutter + generated payloads/generator + Rust edge ≈ 67k–75k lines across generated/hand/shell sources; passive stack ≈ 2.5–3k; Stage 3 legacy ≈ 4–5k; result/presentation/envelope ≈ 1–2k additional beyond audit estimates.

## 4. Cutover sequence

Slices are ordered; each is a landed PR train with deletions in the same change. Gates run one repository at a time under `workspace/with-build-lock.sh`; API/test baselines are regenerated with scripts only. Slices marked "same train" must not release between them; main compatibility is restored at the end of each train, not by carrying old behaviour in release.

### Slice 0 — Close current work and freeze old paths

Goal: start from a clean, green baseline with the already-landed decisions.

- Land the uncommitted static-projection hardening slice (shared `ReadModelValidationContext`/`ReadModelCompatibilityRules`) and let the Cut 3b owner finish/land its WIP (`ModuleManifest`, `ModuleTrust`, pack/schema/scripts) with its owning gate. Do not stack new work on unlanded files.
- Apply immediate deletions in section 3.1; record ADRs for host/application boundary, static catalog/read-model contract, transport decision (no language-neutral wire), and Avalonia desktop license.
- Add Respect pin bump prerequisite ticket: consume Respect 1.1 structured invocation + `Diagnostic.Details` from the fresh package, update `Directory.Packages.props:17-20`, regenerate Rook API baselines where the public surface changes.
- Acceptance: owning gates for hardening and Cut 3b green; zero-work sentinel green; `workspace/verify.sh` green; no uncommitted Cut 3b-owned files; baseline/ADR entries recorded.
- Sibling impact: Respect repo package release (or coordinated local feed) before S2; none in modules/games yet.
- Risk: low; this is sequencing, not redesign.

### Slice S1 (a) — `Re.LauncherHost` and passive collapse

Goal: one host library and one passive router; delete the second passive implementation instead of wrapping it.

Files/contracts touched:

- New `src/Re.LauncherHost/**` (internal project): `LauncherHost`, `LauncherHostOptions`, `PassiveHost`, `StaticReadModelStore`, shared `ReadModelCompatibilityContext`, surface builder/publisher, active + daemon generation composition moved from `src/Re.Cli.App/Program.cs` (`Program.cs` 1,377 lines reduced to thin entry).
- Move `PlatformVocabularyPlugin` from `src/Re.Cli/PlatformVocabularyPlugin.cs` to host/composition (it is used by both CLI and daemon composition; `Program.cs:211,1053`); move `ReCliApplication.CreateWithSurface` surface building into host-owned surface projection.
- Delete/collapse: `PassiveCliRead.cs`, `PassiveLibraryRead.cs`, `CommandSurfaceReadModel.cs` (keep one shared store/snapshot reader in host), `PlatformStatusReadModel*.cs`, `CompletionQueryFastPath.cs`, `Completion/*` separate cache/plugin merged into catalog-generation snapshot publisher/reader, `ProductSettingsReadModel.cs`, `LauncherGuide.cs`, `PlatformCommandRoots.cs`, duplicated `Groups`/rank synthesis, passive renderer duplicates in `RespectAdapter.cs`, `SandboxBrokerWorkerDispatcher.cs` if not already deleted in S0. Keep `ShellCompletion` scripts + AOT `rl-complete` reading the shared completion snapshot.
- One temporary seam: `StaticDescriptorSource = ActiveCompositionCapture` (owner CliHost), which still fills the single hardened snapshot format from built declarations and catalog generation; removed in S5 when `GeneratedDescriptorSource` replaces it. No new snapshot schema or validator.
- Shared group/root/order synthesis reads descriptor metadata; passive and active use one helper. Dynamic roots recorded in snapshot fall back to active path; daemon reload publishes the host generation's catalog and derived models consistently (platform command surface snapshot policy documented: daemon generation composes modules and publishes generated descriptors/read models, not a partial CLI surface).
- Move `ProductSettingsReadModel` content into host settings read path; ensure bundle seed only applies when profile has no catalog state.

Deletions/merges in same slice: net ~2.5–3k lines (section 3.2 passive stack); sibling `Re.Module.Library` adapters migrated/deleted; stale docs/performance references updated.

Acceptance tests/guards:

- Active-vs-passive parity for root/group/leaf help, `status`, `library list|show`, `module list|show|audit|schema`, completion; dynamic-root fixture falls through to active.
- Shared compatibility tests: scope mismatch, product version, module contract version, trust mode, stale/cross-scope/generation mismatch, bundle-only-when-no-catalog-state, corrupt snapshot.
- `scripts/check-passive-zero-work.sh` sentinel inert (no product.db/jobs/vault/PluginHost/module code); package smoke asserts no `$HOME/.net` extraction for passive commands.
- Full 100-sample passive matrix: help p95 ≤100 ms, status ≤150 ms, module list ≤100 ms, completion/version/helper budgets; `module audit` bounded/precomputed at 1001 modules (no linear 600 ms scan); measure start/assembly/DB counters.
- Surface built once per run (no duplicate `Surface(host)`/`Publish` counter test); daemon reload generation/catalog pointer tests.
- Gate script updated to run passive checks from new host; test baseline updated deliberately for deleted/renamed test files.

Sibling impact: `rook-modules` (`Re.Module.Library` adapters), packaging `scripts/package-cli.sh` seed layout and passive smoke, docs/performance. No `rook-games` source changes. `rook-core` unchanged.

Rollback/risk: medium-high. Correctness relies on exact exit codes/JSON and fallback when snapshot missing/incompatible; keep active-path fallback on missing/stale snapshot so a bad seed never breaks commands. Roll back by reverting the slice; no durable schema migration (the read-model schema stays one format). Monitor process startup and zero-work sentinel first.

### Slice S2 (b) — Result/envelope/diagnostics cleanup and presentation removal

Goal: one typed result/error/diagnostics contract and one presenter path; delete result/presentation duplicates.

This slice has two parts that are distinct for contract safety:

- **B1 (can land right after S1): host/CLI-local.**
  - Add canonical `Re.Product.Api` contract records for diagnostics/errors/next actions/plans/consent/operation summaries/events/prompts (shared with S3; files under `src/Re.Product/Api/`). Reconcile `OperationDiagnostic` (`src/Re.Module.Contracts/Application/OperationModels.cs:32`) into one type with `Details`, `Hint`, `Actions`, `Path`.
  - Replace `CommandEnvelope.cs` (417) parsing/heuristics: delete English field-label scraping and prose `Next` argv parsing (`CommandEnvelope.cs:130-148,216-219`); use Respect 1.1 structured envelope with `Diagnostic.Details`; one exit-code/status mapping; delete `RichRenderer`/`FetchRenderer` duplicate paths and passive renderer path; terminal presenters consume typed results/API.
  - Replace `RespectAdapter` reflection input/type rebinding with Respect structured invocation (`StructuredInvocation.Bind`), retain only argv descriptor binding and presentation. Keep one compatibility adapter (`LegacyModuleResultPresenter`, owner ResultCut) for module handlers still returning `ProductCommandResult`/`RichProductResult`; removed in S5/B2.
  - Keep exact boundary invariants tested: `--json` envelope shape (`contractVersion`, `status`, `exitCode`, `data`, `nextCommands`, `diagnostics` with `details`), exit codes 0/1/2, no label/prose parsing, secret redaction, diagnostics details preserved.
- **B2 (lands atomically with S5's Stage 3 commit): module-facing presentation removal.**
  - Remove from `Re.Module.Contracts` and `Re.Module.Sdk`: `ProductCommandResult.Fields`, `RichProductResult`, `ProductPresentation.cs`, `FetchPresentation.cs` (230), `FetchView`/`IFetchPresentable`, `ProductError.Next`, `IProductOperations.ExecuteAsync(string,object,...)`/`ProductCommand<T>`, `Next`/argv fields from contract payloads. Move presenters to `Re.Cli`/`Re.Cli.UiKit`; delete `Re.Cli.UiKit` references from `Re.Module.Sdk`, `Re.Module.Testing`, bundled modules and `Re.Module.Contracts`; migrate Minecraft's UiKit exception to a typed payload/CLI presenter.
  - Merge `ModuleInventoryPresentation.cs` (380) with module management presenter; delete duplicate presentation fields. Delete CLI-shaped payload records in `Re.Product/LauncherSurfacePayloads.cs` (214), `LauncherCommandCatalog.cs` (37), `LauncherContract.cs` argv/next fields, `SharingPayloads.cs` duplicates where merged into API/domain records.
  - B2 runs with S5 because contract 4 packages cannot keep loading while public types disappear; the Stage 3 cut refuses legacy packages and regenerates module handlers against generated operation contracts.

Files touched (B1): `src/Re.Application/Operations/CommandEnvelope.cs` (delete/replace), `src/Re.Cli/RespectAdapter.cs`, `src/Re.Cli/RichRenderer.cs`, `FetchRenderer.cs`, `JsonPrompt.cs` mapping, `src/Re.Product/Api/**` (new diagnostics/next-action types), `src/Re.Cli.App/*` presenter call sites, `ModuleInventoryPresentation.cs`. (B2): `src/Re.Module.Contracts/Product/{ProductContracts.cs,ProductPresentation.cs,FetchPresentation.cs,LauncherContract.cs}`, `src/Re.Product/{LauncherSurfacePayloads.cs,TypeForwards.cs}`, `src/Re.Module.Sdk/*`, `src/Re.Module.Testing/*`, official modules/games using presentation/UiKit.

Acceptance tests/guards:

- Golden CLI envelope + exit-code tests for success, refusal, usage, long-running/operation result; assert `data` typed payload, no `fields` label scraping, diagnostics `details` survive, `nextCommands` are structured-derived.
- Reflection/reference guard: `Re.Product.Api` and `Re.Module.Contracts` contain no presentation types (`PresentationView`, `FetchView`), no `--yes`/`NextCommand`/argv fields in API/module contracts; `Re.Module.Sdk` references no UI/host/runtime assemblies (after B2).
- Secret redaction tests across errors/diagnostics/events/logs; all product failure paths carry typed codes (no `command.failed` collapse); state/domain outcomes remain normal results.
- All tests that pinned `fields`/English diagnostic ordering/prose Next are deleted or rewritten for the typed contract; docs `gui-contract.md`/`cli.md` rewritten.
- Sibling repos build consumers green after B2: all official modules/games migrated to typed descriptors/generated handlers (Stage 3 train).

Rollback/risk: medium-high for B2 because it is a breaking public SDK and script-visible CLI contract. B1 can be reverted independently before B2. Protect boundary invariants with golden tests before deletion; coordinate B2 with Stage 3 cut checklist and never hand-edit API baselines.

### Slice S3 (c) — Application/GUI API v0 on core flows

Goal: one versioned surface-neutral application API used by CLI presenters, daemon and desktop; implement the first real journeys over existing workflows, deleting CLI-shaped adapters as each flow migrates.

Contracts/files:

- `src/Re.Product/Api/`: `ApplicationApiVersion` (major 1, minor 0), `PageRequest`/`Page<T>`, `ApiDiagnostic`/`ApiError`/`NextAction`, `Effect`/`ConsentGrant`/`EffectPlanView`, operation event/prompt/answer/operation summary/handle contracts, state events/cursor, `IApplicationApi` composed of:
  - `IOverviewApi` (`GetOverviewAsync`, `GetGameAsync`, `GetDoctorReportAsync`),
  - `IGamesApi` (targets query/get/plan/select/create/delete/checkpoints, `PreviewLaunchAsync`/`LaunchAsync`),
  - `IContentApi` (profiles, search/plan/apply/toggle/reorder/sort, deployment state/plan/apply/verify/ingest/purge, packs, content updates with plan+consent),
  - `IAccountsApi` (`QueryAccountsAsync`, bindings, `SetAccountBindingAsync`, login/refresh/remove operations; non-secret `AccountSummary` only),
  - `IModulesApi` (`GetModuleCatalogAsync`, `QueryModulesAsync`, `GetModuleAsync`, `AuditModulesAsync`, registry query, install/update/rollback/remove plan+operation),
  - `IOperationsApi` (`QueryOperationsAsync`, `GetOperationAsync`, `WatchOperationAsync`, `CancelOperationAsync`, `AnswerPromptAsync`),
  - `ISettingsApi` (settings snapshot/get/set, local identity, launcher update check/apply/rollback),
  - generic module operations (`QueryModuleOperationsAsync`, `GetModuleOperationSchemaAsync`, `InvokeModuleOperationAsync`, `StartModuleOperationAsync`) using schema IR descriptors; v0 proves it with a generated fixture operation (preflight + consent + prompt/cancel) through the host runtime, not a second legacy path.
- `src/Re.Application/Api/`: `ApplicationApi` implementation over existing workflows/registries/services; `OperationCoordinator` over `OperationSessionHost`/`OperationEventHub`/`IOperationLedger`; `EffectPlanner`/consent hash validation; `StateHub` revision/catalog generation; `ApiErrorMapper` preserving stable domain codes; move `GameStatusProjection` from `Re.Cli/Commands/PlatformStatusCommand.cs` into `Re.Application`/contracts; move `ProductSettingsService.cs` (226) implementation from `Re.Cli.App`; split typed module management out of `ModuleManagementOperations.cs` (2,881) with CLI authoring commands kept CLI-only.
- CLI adapters for migrated flows call `IApplicationApi` and presenters render typed results; old plugins/payload records for migrated flows deleted in the same slice (per `gui-api-design-proposal.md` migration table). No argv assembly/preflight heuristics for GUI.

Deletions/merges: flow-level `Launcher*View`/`LauncherNextCommand`/`LauncherPlayView`/argv-next fields, `OverviewProductPlugin` payload logic replaced by API projection, `ProductSettingsService` moved out of CLI, `IProductOperations` string/object dispatch removed from migrated platform flows (final removal in S5/B2), duplicate `AccountListing`/sharing payload views merged or deleted, `GameStatusProjection` moved.

Acceptance tests/guards:

- API contract tests + source-generated `JsonSerializerContext` AOT build; no reflection/CLR type binding in API path.
- Each effectful flow has plan/preflight test: plan hash binding to inputs+state generation, missing/empty/mismatched grant refused (`consent.required`/`consent.plan-mismatch`), host re-plan under lock, `--yes`/`Confirmed` not used in API.
- Operation event tests: exact replay from sequence, gap/resync, prompt answer validation (stale/finished/wrong prompt), cancel cleanup, disconnect survival; no secrets in events/errors/logs/history.
- State/cursor tests: page cursor bound to query+generation, stale cursor returns current generation, domain invalidation by generation/revision.
- CLI-vs-API parity tests on migrated flows: same domain result/typed diagnostics for equivalent CLI command and API call; every product failure path typed with stable domain code.
- Presentation types absent from API/module contracts (guarantee from S2); domain contracts/golden schemas committed.
- Sibling impact: none required for v0 wrappers (existing module interfaces/workflows used); `Re.Module.Library` already migrated; document deprecated CLI payload types for module owners before S5.

Rollback/risk: medium. API major version is additive; CLI can switch flow-by-flow within slice with tests; domain state unchanged so rollback is code-only. Risk of scope creep: do not implement every domain method to "complete" v0; implement declared v0 flows end-to-end and leave maintenance/authoring tools CLI-only.

### Slice S4 (d) — Daemon in-process execution, typed C# transport, Rust edge retirement

Goal: daemon owns one host/ledger and executes operations in-process; one typed C# daemon protocol replaces argv command sessions and double encoding; Rust edge/proto/old command frames deleted with Flutter cutover.

Files/contracts:

- New `src/Re.Daemon.Protocol` (internal): versioned handshake/request/response/event DTOs and framing/codec referencing `Re.Product`; source-generated JSON context; one serialization pass, no `payload_json`/`data_json` strings, diagnostics details/operation summary fraction/stage preserved, host timestamps once, token/endpoint precedence one implementation (fix `%APPDATA%` vs `%LOCALAPPDATA%` mismatch).
- New `src/Re.Daemon` (internal server): `DaemonServer` hosting `Re.LauncherHost` generation(s) and `IApplicationApi`; daemon control (`status`, `stop`, `reload`, `list`, `attach`, `cancel`, `answer`) over the same client; startup lock/lease, single instance, recovery, scheduled updates, reload drain/atomic generation swap, loopback-only endpoint/token rules.
- New `src/Re.Daemon.Client` (internal library): `IApplicationApi` proxy + operation watch/answer/cancel/state subscriptions + daemon control; used by `Rook.Desktop.Core` and CLI `rl daemon ...`.
- `Re.LauncherHost` runtime changes: wire `ApplicationRuntime`/`OperationSessionHost`/`OperationEventHub`/`IOperationLedger` into daemon generation; non-isolated release-member operations execute in-process via generated/typed handlers; isolated operations only via `Re.Host/Sandbox` broker + `Re.Sandbox.Worker`, fail closed; prompt/progress direct callbacks; module reload drains and swaps generation without second ledger.
- CLI `rl daemon` commands become CLI presenters over `Re.Daemon.Client` control (launching `rl daemon run` via relocated daemon launcher remains valid); no `RunCommand`/`StartCommand` argv RPC.
- Deletions: `CommandSessionHost.cs` 1,415; `CommandHistory.cs` 28; `DaemonCommandHistory.cs` 90; old `DaemonProtocol.cs` 256; old `DaemonServer.cs` 712 / `DaemonGateway.cs` 365 / `DaemonClient.cs` 97 replaced/moved; `CommandEnvelope.cs` already gone in S2; `DaemonProductPlugin.cs` argv wrappers trimmed/deleted; `CommandSessionHost` child `rl --json --no-color` spawn (`CommandSessionHost.cs:257,730,962`) gone.
- Timing seam: existing Flutter still calls Rust `rookd` → old daemon command frames until S6. In S4a, old command frames execute through the in-process host adapter (no child `rl` process) and are frozen (no new commands/features). In S4b/S6, delete Rust `daemon/` (2,910 lines + Cargo), `protocol/rook/v1/launcher.proto` (197), Dart proto (2,556) / gateway (299), old command frames, and `rookd` packaging/gates. No new `RunCommand`/`StartCommand` wrappers may be added; guard test asserts daemon path has no `Process.Start` of `rl` and no argv RPC.

Acceptance tests/guards:

- No child `rl` per operation (static guard on daemon/application assemblies and runtime test); operation latency measured with daemon first cached page ≤50 ms p95 and operation start without process spawn.
- One ledger/one truth: reconnect/replay by sequence, terminal durable, sequence gap resync, prompt answer stale/finished refusal, cancel, timeout, large frames, concurrent clients, crash/recovery, reload drain; restart survives game sessions per existing invariants.
- Protocol conformance: golden envelopes for diagnostics details, operation summary fraction/stage, timestamps, no stringified JSON, API major/minor + catalog/trust/module-contract handshake refusal; Linux/Windows endpoint/token parity tests.
- Sandboxed operations refuse fail-closed when helper/profile unavailable (`sandbox.unavailable`), never silently run in-process; separate placement test.
- Packaging/gate: single `rl` + native helpers, no `rookd` binary; old command frame tests removed with S6.

Sibling impact: no module/game logic changes; packaging/desktop/gate delete Rust `rookd` build; `workspace/workspace.json`/CI workflows remove Rust toolchain/daemon packaging where applicable; docs (`gui-contract.md`, `cli.md`, `architecture.md`, daemon README) rewritten. `protocol` retains only module schema/package artifacts.

Rollback/risk: high (lifecycle/transport). S4a in-process command execution preserves the old wire temporarily so existing clients keep working; typed protocol is versioned and tested; no persistent state format change except ledger history migration must be explicitly handled (existing durable ledger retained, remove command history rows only if proven compatible; do not resurrect old command sessions as new operations). Do not keep old and new daemon transports long-term: delete in the same release train as Flutter.

### Slice S5 (e) — Static descriptor/schema pipeline and Stage 3 single cut (includes B2)

Goal: one generated descriptor/schema source of truth; coordinated Stage 3 breaking train completes exactly once; static read models and module operations come from generated descriptors; old formats/authoring/worker paths refused and removed.

Files/contracts (one coordinated multi-repo breaking train with `sandbox-roadmap.md:136-166`):

- Contract/constants: bump `ModuleContract.Version` 4→5 (`src/Re.Module.Contracts/ModuleContracts.cs:21`), move/own canonical contract version/constants and descriptor/schema IR contract types in `rook-core` per Stage 0 ownership; update `contracts.lock.json`, API baselines via scripts.
- Generator/emitter: extend `tools/Re.ContractGen` schema IR (`ContractSchema.cs:44-79`) for records/enums/bytes/list/optional/tagged results/file or opaque refs/maps/effects/limits/bounds; emit canonical descriptor JSON + schema digest + C# handlers/clients/validators + WIT + generated fixture; delete hand-built `JsonDescriptorText`/hardcoded package format; one emitter shared with `ModuleSignaturePayload` and signing scripts (`scripts/sign-module.sh`, `check-module-signing.sh`).
- Manifest/package/signature/registry exactness: `ModuleManifest.cs` schema 5 exact, package format 2 exact; `ModuleTrust.cs` signature v6 domain-separated canonical JSON only, delete v1-v5 canonical paths, revocation fallback and `SignedEntryOnly`; `ModuleRegistry.cs` format 2 exact with namespace/publisher enrollment, revocation sequence/watermark; all 29 official packages/manifests/templates regenerated; legacy entries refused.
- Descriptor pipeline: build-time generated descriptors replace runtime `[Command]` reflection scanning; signed descriptors bound in package/release inventory; catalog generation store consumes descriptors via data-only inspector; derived command surface/completion/module inventory/module operation schemas generated from the same generation; swap `StaticDescriptorSource` seam from active capture to generated descriptors and delete active-capture publisher/format (keep single hardened compatibility rules/store); group/root/order metadata from descriptors.
- Authoring/SDK/testing: remove `IModuleBuilder`/`ILauncherModule.Register` public path, generated dispatcher/handler interface used by release members and guests; remove `ModuleExecution.Isolated` and `RL_MODULE_WORKER`/self-hosted worker (`WorkerPrompt.cs` 198, `ReCliApplication` worker paths, `Program.cs` worker paths); split `Re.Module.Sdk` into thin guest authoring package (no host/kernel/application/Platform.Local/UI/SQLite/Skia/Spectre); replace `Re.Module.Testing`/`ModuleTestHost` (1,187) with generated dispatcher + deterministic test broker and migrate module tests; delete `LegacyRootImport.cs` (1,345) + plugin + tests + docs section; enforce `ModuleReleaseInventory` (runner/policy/dependency fields) in loader exact-match authority; remove legacy root/grant/trust/settings migration.
- Platform host: after generated descriptors feed the catalog, delete active-capture descriptor source/reflection declaration scanner; module management operations use typed service + generated operation registry; Stage 3 ledger/approval/plan handles reused by host coordinator (`sandbox-roadmap.md:169-174`).
- B2 from Slice S2 lands here: module presentation/result removal, UiKit out of SDK/modules, presentation types removed from public contracts, generate first-party/official handler contracts from schema IR.
- Flutter coordination: `Re.PayloadGen`/payload-schemas/Dart payloads cannot survive this cut; S6 deletes Flutter/Rust edge before or in the same landing train as S5 (see section 4 ordering note); Stage 3 desktop proof is observed through Avalonia + `Re.Daemon.Client`, not Flutter.

Acceptance tests/guards:

- One generated fixture works end-to-end through CLI, daemon, and Avalonia desktop (generated descriptor, schema validation bounds, preflight plan/consent, prompt/cancel); release-member and guest share generated validation path; guest has no CLR reflection/handle access.
- Upgrade/disable/revocation/recovery/rollback/refusal tests; legacy manifest/signature/package/registry/root/worker entries refused with exact reason codes; all previously bound signature fields remain bound (reordered declarations/files/tamper/package-format tests).
- Passive read models generated from descriptor generation: help/completion/inventory/status/library parity and zero-work sentinel; passive budgets on full 100-sample matrix; module audit scale bounded; catalog generation published on startup/daemon reload and invalidated atomically.
- Schema IR canonical digest matches descriptor signature emitter for every fixture; no second canonical JSON emitter (grep/test guard); no `Re.PayloadGen`/custom payload-schemas format after cut.
- Contract locks/API baselines regenerated with scripts; `gate.sh` green for rook and each affected repo, run sequentially under workspace lock; `workspace/build-consumers.sh` green for all consumers.

Sibling impact: all managed repos: `rook-core` (IR/constants/contracts/locks), `rook-modules` (13 modules + 4 bundled, descriptors/manifests/tests), `rook-games` (11 games + drg-mint, descriptors/manifests/tests), `rook-registry` (format 2 indexes/signing/revocation/verification), `rook-devkit` (generator/template/skills/diagnostics), `rook` (host/analyzer/SDK/testing/packages/gates); `ReLib` unchanged unless a generated consumer requires maintenance. Update `docs/security.md`, `module-sdk.md`, `module-schema.md`, `known-gaps.md`, compatibility/support matrices, protocol schema files, ADRs in the same cut.

Rollback/risk: very high (security/trust/cross-repo). No half-cut shims by rule; develop behind the single coordinated branch/train with explicit fixture tests; do not open external admission on this cut; if the train fails before landing, no partial repo may merge contract 5/package 2/signature 6 artifacts. Preserve legacy package originals as inert migration candidates per `module-sandbox.md`; never execute legacy entries on recovery.

### Slice S6 (f) — Avalonia client cutover and Flutter/`prism_ui`/Rust edge deletion

Goal: replace the desktop with a new C# Avalonia client over `IApplicationApi`/`Re.Daemon.Client`; delete Flutter, `prism_ui`, Dart payload/proto, `Re.PayloadGen`, custom payload schemas, Rust `rookd`, gRPC/proto and obsolete desktop scripts. This slice's Flutter/Rust deletion is ordered with S5 so the legacy payload codegen is gone, not ported.

Projects/files:

- `apps/desktop/Rook.Desktop.Core` (net10, no Avalonia): view models/services, query cache keyed by state revision/catalog generation, operation coordinator, prompt/consent/preflight coordinator, error/diagnostic presenter, pagination/cursor handling; depends on `Re.Product` + `Re.Daemon.Client`; tests use in-process host or explicit fake implementing `IApplicationApi`.
- `apps/desktop/Rook.Desktop.App` (Avalonia 12, net10, CommunityToolkit.Mvvm, compiled bindings, DI): shell, views, design tokens/theme, native StorageProvider/clipboard; vertical journeys:
  1. shell, first-run/overview, game workspace, operations + prompt/consent/error;
  2. library, content/mods (drag/drop, plan/preflight), accounts, modules/registry (catalog-generation invalidation);
  3. settings, updates, diagnostics, stats, sharing, party, tools; module-declared operations via generic schema form only.
- Tests: `Rook.Desktop.Core.Tests` (VM/coordinator/cache/prompt/consent/error), `Rook.Desktop.App.Headless.Tests` (Avalonia.Headless), `Rook.Desktop.Integration.Tests` (real daemon via `Re.Daemon.Client`, explicit test mode; no silent fake fallback in packaged builds). Add projects/tests to `rook.slnx`/test baseline or a sibling solution built by gate.
- Deletions in the same slice: everything in section 3.2 Flutter/GPL/Rust rows: `apps/desktop/lib/**` 40,281, `apps/desktop/test/**` 4,237, `prism_ui` submodule + `.gitmodules` entry, `Re.PayloadGen` 707, `protocol/payload-schemas.json` 8,765, Dart proto/gateway (2,556/299), `daemon/` Rust crate and `protocol/rook/v1/launcher.proto` 197, old daemon command frames/legacy protocol, Flutter desktop/package/install/gate scripts and branches, `check-gui-payloads.sh`; GPL entries in `LICENSING.md`/third-party docs updated for MPL-2.0 desktop.
- Contract behavior in client: handshake validates API major/minor, daemon version, module contract version, catalog generation/digest, trust mode; typed errors/diagnostics only; no label/field scraping or argv assembly; state events invalidate by domain/generation; operation watch replays by sequence and resyncs on gaps; prompt answers validate prompt id; cancel explicit only; secrets redacted; plan/consent UI never grants authority; no `RunCommand`/`StartCommand`/`CommandForm` argv path for platform screens.
- Packaging/release: `dotnet publish` self-contained, bundle only launcher/daemon host + needed native helpers; rewrite `desktop.sh`/`package-desktop.sh`/`package-windows.ps1`/`install-desktop.sh`/gate desktop steps for Avalonia; license check; remove Flutter/Dart/protoc requirements.

Acceptance tests/guards:

- VM + headless + real-daemon integration in gate: overview, game workspace, content plan/apply, account login prompt/answer/stale, module catalog/install, settings, operation progress/cancel/reconnect/reload, error diagnostics, state invalidation.
- Real daemon tests cover prompt answer/stale, cancel, reconnect/replay, timeout, large frames, module reload, Windows endpoint parity; unknown/unsupported handshake refused.
- Grep/architecture guards: no `RunCommand`/`StartCommand`/argv assembly in desktop code; no `FakeLauncherGateway` in packaged path; no Flutter/`prism_ui`/HyPrism/GPL references; no `Re.PayloadGen`/`payload-schemas.json`/Rust crate refs; gate desktop checks run without Flutter/Dart/protoc.
- Packaging smoke Linux (primary) and Windows; license/notice check; `workspace/verify.sh` clean.
- Budgets: daemon first cached page ≤50 ms p95, desktop cold start measured/recorded; passive budgets unchanged.

Sibling impact: no module/game logic changes; workspace CI/packaging/release workflows remove Flutter/Rust toolchains; docs README/install/packaging/gui-contract point to Avalonia; `rook-registry` unaffected.

Rollback/risk: high (release packaging/licensing/UX). Do not ship both clients; land after Avalonia parity checklist for required journeys, keep old release artifacts out of new installers, roll back only by reverting the train before release. Early Avalonia spike covers Wayland/X11/I18N/fractional scaling/custom chrome risks (`cli-gui-roadmap.md` Avalonia validation) before slice commitment.

### Slice S7 (g) — Test, gate and script ownership consolidation

Goal: one owner per guard and test assembly; remove residual scripts tied to deleted stacks; make the gate enforce the target architecture rather than the old one.

Files/contracts:

- Test ownership: split/reassign `tests/Re.Cli.Tests` (currently ~24,650 lines / 90 files) into CLI adapter/presenter/binding tests, `tests/Re.Application.Tests` API/workflow/operation tests, new `tests/Re.LauncherHost.Tests` (bootstrap/passive router/compatibility/catalog generation/reload), `tests/Re.Modules.Tests` (descriptor/schema/trust/catalog/Stage 3 refusals), `tests/Re.Daemon.Tests`/client contract tests, desktop tests. Delete tests that only pin old passive/preprocessing/presentation/argv/envelope behaviour; rewrite guards for new contracts. Keep serial test assembly constraints only where Console/AnsiConsole process globals remain; remove those globals from host/API paths so new tests can run isolated.
- Gate (`gate.sh`): remove Flutter/payload/proto/Rust daemon steps; add steps/: build warning-as-error, contract locks verify, compatibility matrix, module schema, static descriptor/schema generation check, architecture dependency-direction guard, passive zero-work sentinel + full passive benchmark matrix, snapshot compatibility/mismatch tests, daemon in-process/no-child guard, daemon integration (prompt/cancel/replay/reload/Windows endpoint tests where host supports), Avalonia headless/real-daemon integration, packaging smoke, license check. Keep skip baseline and per-assembly test baseline enforcement; regenerate `tests/test-baseline.txt` with `scripts/update-test-baseline.sh` and review changes explicitly; never hand-edit API/test locks.
- Scripts ownership: delete Flutter/gui/desktop/daemon legacy scripts (`scripts/check-gui-payloads.sh`, `check-desktop-daemon.*`, `check-desktop-package.sh`, `check-library-desktop.sh`, `desktop.sh`, `desktop.ps1`, `package-desktop.sh`, `package-windows.ps1`, `install-desktop.sh`, Rust build/package hooks; ~list in section 3.2); replace desktop build/package with Avalonia dotnet scripts; update `scripts/package-cli.sh`/`install*.sh` for catalog generation seed/one binary; keep `check-passive-zero-work.sh`, `bench-passive-cli.py`, `check-sandbox-qualification.sh`, `bench-sandbox-worker.py`; add `check-architecture.sh` rules (Re.Product/Application no CLI/Host/UiKit/transport; Re.LauncherHost no CLI/UiKit/Daemon; UiKit only CLI; Re.Module.Sdk thin no host/runtime/UI deps; no game names in shared code; no secrets in logs/events/public contracts; no argv in desktop). Consolidate duplicated cross-repo tools noted in `sandbox-roadmap.md:148-150` (`build-registry.py` copies) where owned by Stage 3.
- Docs: update `docs/cli.md`, `docs/gui-contract.md`, `docs/architecture.md`, `docs/sandbox-roadmap.md`, `workspace/README.md`, `workspace/performance-roadmap.md`, friction ledger entries for deleted paths and new guards; keep `docs/adr/` decisions linked.

Acceptance tests/guards:

- `./gate.sh` green with exact captured after last edit; `workspace/verify.sh` green; `workspace/build-consumers.sh`/`train.sh` green for all managed repos.
- Architecture guard tests fail on a synthetic violation (new CLI ref from Application, argv in desktop, presentation in module contracts, missing snapshot compatibility check, child `rl` spawn in daemon).
- No orphan script references (`grep` check for deleted script names in workflows/docs/gate); no skipped tests added without recorded baseline rationale; test baseline totals deliberately updated for removed/rewritten tests.
- Sibling repos: rook-modules/rook-games gates run generated descriptor/schema checks, testing-package replacement checks, template/SDK consumer checks; rook-registry gate checks format 2/revocation/refusal; rook-core gate checks contract/constants/IR generation.

Rollback/risk: medium. Gate is the authority; land each slice's script/test changes with that slice, keep S7 for residual consolidation only. Never reduce baseline to hide failures; if a guard is temporarily red, fix the slice rather than disabling the check.

### Landing order note for S5 and S6

The Stage 3 authoring/package cut (S5) removes the legacy declarations that Flutter's payload generator and desktop tests consume. Do not port Flutter's schema generator. Land in one release train: (1) generator/schema pipeline and fixture (S5 prep), (2) Avalonia app + daemon client platform screens on API v0 (S6), (3) delete Flutter/`prism_ui`/Dart payloads/proto/Rust edge and old daemon command frames (S6 deletions), (4) execute the coordinated Stage 3 manifest/package/signature/registry/contract cut across repos including B2 module presentation removal and generated descriptors (S5). Observe the Stage 3 exit gate through CLI, daemon and Avalonia (`Re.Daemon.Client`) before release. Intermediate main after step 3 stays green because Avalonia's module-form path is tested against generated fixtures and platform flows use typed APIs; no old client survives step 3.

## 5. Non-goals, anti-goals, freeze list and invariants

### Non-goals during this cut

- Porting Flutter pages, `prism_ui` widgets/shaders, HyPrism code/assets, Dart payload models or the custom Flutter codegen.
- Building a language-neutral wire or moving gRPC servers into C#; adding remote/network daemon transport, HTTP API or multi-machine operation.
- Adding a second application core, second daemon/ledger, in-process GUI core, second static descriptor/projection format, second diagnostics/envelope parser or second completion cache schema.
- Preserving old passive allowlists/fast paths, `RunCommand`/`StartCommand` argv RPCs, `CommandSessionHost` child `rl` execution, generic `CommandForm` argv building for platform screens, or a silent fake backend in packaged desktop builds.
- Writing migration shims for legacy roots, grants, trust, settings, signature v1-v5, manifest schema 1-4, registry format 1 or old worker protocol; automatic translation is forbidden (explicit inert inspection/refusal only).
- New rich CLR/callback/live-handle contracts across the module/sandbox seam; new `Re.Cli.UiKit` usage in modules; new presentation types/fields in module contracts or GUI payload DTOs.
- Adding new GUI/API surfaces for authoring/maintenance tools (`module new/pack/check/schema`, storage/trust/backup debugging) beyond CLI/tooling unless a real user journey requires it; adding MCP features beyond keeping its adapter over the same descriptors/API.
- Qualifying new sandbox platforms (Windows/macOS) or opening external module admission during this cut; those remain separate sandbox stages.

### Freeze list (until the owning slice lands)

| Frozen item | Until |
|---|---|
| New passive command, fast path, allowlist, snapshot format or read-model validator | S1/S5 (one host passive router + generated descriptors) |
| New presentation type/field in `Re.Module.Contracts` or GUI payload records; new `Re.Cli.UiKit` use in modules | S2/S5 |
| New platform-screen argv call/`RunCommand`/`StartCommand` wrapper in GUI or daemon; new wrapper/adapter around an old path without deletion in the same/next agreed slice | S4/S6 |
| New hand-written payload/view model duplicating a contract; new duplicate envelope/diagnostics parser; new per-invocation reflection binding | S2/S3/S5 |
| New descriptor/schema/projection format or captured snapshot field before Stage 3 | S5 |
| New legacy-format compatibility or half-cuts in contract/manifest/package/signature/registry | S5 single cut |
| New game-specific branch outside game modules; new platform capability behaviour in CLI/desktop | always |
| New script/gate branch tied to Flutter/`prism_ui`/Rust edge | S6/S7 (delete with slice) |

### Invariants that must remain true at every slice

- **Surface-neutral core.** Behaviour lives in `Re.Application`/host; `Re.Product`/`Re.Application` have no CLI/UiKit/argv/prose/presentation dependencies; CLI, daemon, GUI API and MCP are thin adapters over the same operations. No game-specific platform code; extensions are module-declared (descriptors/schema, host-owned policy/state).
- **One ledger and one daemon truth.** Only the daemon-hosted runtime owns durable operations/recovery/scheduled work/reload; clients reconnect by operation id + sequence; snapshots/cursors/plans bind catalog generation/digest/scope/trust/module contract; stale/mismatched data is refused, not silently reused; passive read models never launch/apply authority.
- **No secrets crossing.** Credentials, tokens, vault handles and secret prompt answers never appear in API events/results/errors/logs/history/descriptors/packages; redaction is recursive at boundaries; host owns credential use with fixed recipient/purpose; guest gets no raw credentials.
- **Sandbox fail-closed.** Missing/unqualified controls/profile yields typed `sandbox.unavailable`; no fallback to trusted in-process execution; external packages are guest-only; install/update/verify never executes package code; release members only by exact protected release inventory; package manifest/schema/signature/registry versions stay exact after the single cut.
- **Exact boundary contracts.** CLI `--json` Respect 1.1 envelope (`contractVersion`, `status`, `exitCode`, `data`, `nextCommands`, `diagnostics` with `details`) and documented exit codes (`docs/cli.md:80-87`); daemon handshake/API major + catalog generation/digest + trust + module contract version; per-operation schema refs/digests and generated validators enforce input/output bounds; no JSON stringification or double encoding; no locale/field-label parsing; typed errors preserve domain codes.
- **Consent and plans are host-enforced.** Apply requires matching plan/consent under host lock revalidation; UI flags never authorize effects; multi-step/irreversible operations expose read-only preflight; cancellation is cooperative and terminal cleanup is durable.
- **Package/read-model hygiene.** Passive commands perform zero forbidden work (sentinel); catalog/read-model publication is atomic with pointer swap and pinned readers; bundle seed is allowed only when no catalog state exists; all snapshots use one compatibility contract.
- **Repository discipline.** English repo content; one gate at a time under build lock; API/test baselines regenerated with scripts only (`contracts.sh update`, `update-test-baseline.sh`) and reviewed; never edit another slice's files (notably uncommitted Cut 3b-owned files until its owner lands); docs updated with user-visible/guard changes, not with session narratives.

## 6. First executable wave (after plan review)

Three slices can start immediately in parallel with disjoint file ownership. They assume S0 finishes/lands the existing WIP first: the Cut 3b owner may be the same owner as W3 and lands its WIP commit before touching new files.

| Wave slice | Owner | Owns files (exclusive) | Depends on | Parallel notes |
|---|---|---|---|---|
| **W1 = S1** `LauncherHost` + passive collapse | CliHost | `src/Re.LauncherHost/**` (new), `src/Re.Cli.App/Program.cs`, `src/Re.Cli.App/Passive*.cs`, `CommandSurfaceReadModel*.cs`, `PlatformStatusReadModel*.cs`, `Completion/**`, `CompletionQueryFastPath.cs`, `ProductSettingsReadModel.cs`, `LauncherGuide.cs`, `PlatformCommandRoots.cs`, `src/Re.Cli/ReCliApplication.cs` surface-build hook, passive parts of `RespectAdapter.cs`, `PlatformVocabularyPlugin.cs` move, sibling `Re.Module.Library` read-model adapters (via its repo owner/coordinated edit) | S0 landed WIP; Respect package available for S2 only later | Does not touch `src/Re.Modules/ModuleManifest.cs`/`ModuleTrust.cs`/Cut 3b files, product plugins, or `src/Re.Product/Api/**`; reads existing contracts |
| **W2 = S3 contracts/core slice** `ApplicationApi v0` | ApiV0 | New `src/Re.Product/Api/**`, new `src/Re.Application/Api/**` and tests (`tests/Re.Application.Tests/Api/**`), `src/Re.Cli/Commands/PlatformStatusCommand.cs` (move `GameStatusProjection` out), `src/Re.Cli.App/OverviewProductPlugin.cs` and only call-site updates for moved projection; new `tests/Re.Cli.Tests` API parity files | S0; existing workflows/registries; existing `tools/Re.ContractGen` sample schema for fixture (does not edit generator) | Does not touch `Program.cs`, `ReCliApplication.cs`, passive files, `CommandEnvelope.cs`, `RespectAdapter.cs`, `src/Re.Modules/**`, or Cut 3b files; `ProductSettingsService` move deferred to Slice S2/S3 follow-up after W1 merges to avoid `Program.cs` conflict |
| **W3 = S5 prep** Canonical descriptor/schema emitter + fixture | ContractCut (Cut 3b owner) | Cut 3b-owned files (`src/Re.Modules/ModuleManifest.cs`, `ModuleTrust.cs`, `Management/ModuleManagementOperations.Pack.cs`, `protocol/module.schema.json`, `scripts/check-module-schema.sh`, `docs/module-schema.md`), new canonical emitter/descriptor tests, `tools/Re.ContractGen/*` schema IR extension, `Protocol` signing scripts/tests, new generated fixture + refusal tests; `docs/sandbox-roadmap.md` Cut 3b tracker | S0 WIP must land first under this owner | Disjoint from W1 CLI/host files and W2 API files; stops at fixture/emitter/stage-3 readiness, does not perform the cross-repo binary cut or delete Flutter/daemon paths |

Wave merge order: W1 and W2 can merge in either order (W2's new API project files do not depend on host extraction; its `GameStatusProjection` call-site updates are independent of W1's files); W3 merges independently. After W1 merges, a small follow-up moves `ProductSettingsService` to `Re.Application` using W1's host composition; after W2 merges, Slice S2/B1 switches CLI presenters to `ApplicationApi` and deletes `CommandEnvelope` heuristics. Builds/tests run under the workspace build lock, one gate at a time; no agent runs the full repo gate concurrently.

Next wave decisions after Wave 1 joins: lock the transport ADR (C# typed daemon protocol, Rust retirement), confirm `Re.Product` internal contract policy, and dispatch S2/B1 + S4a once W1/W2 are green.
