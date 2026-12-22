# Module sandbox implementation roadmap

Status: implementation in progress — Linux x86-64 guest module runtime with release-owned `Re.Sandbox.ModuleWorker`, noun-scoped grants with per-profile approval, host-call bridge/capability proxies, confined native-helper command mode and release hardening (bounded HTTP streaming, per-dispatch path/process consent, host-owned account session projection, import staging, Java home inspection, atomic guest store, request-carried launch Arguments, generic `IExternalHandoff`, `ISelectedFileAccess`, host-held `usage: http` credential header injection, host-proxied `IAccountLaunchWorkflow` account material placeholders, forwarded share/server-browser(+join)/netplay/attachment/launch-extension contributions, package components (`components.json`, DRG `drg-codec`; independent `drg-mint` package), generic bounded-JSON contract extension points) landed; `usage: launch`/`tool` credential grants remain unsupported; one game-module model for official and third-party modules with host placement policy (`modules.placement`: `official-guest` default, `official-in-process`, `force-guest`) and an explicit dangerous per-module unsandboxed opt-in (backend/CLI/API; desktop UI pending); Sunrise, SS14, the HoYo family (Genshin, Honkai, HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale and DRG carry grants and run as guests; DRG host-trusted package component (`drg-codec`) refused/skipped under `force-guest` (independent `drg-mint` package follows its own placement policy), unsupported contribution families (`accountProvider`, `storeIntegration`, `daemonHandler`), large-share envelope/blob staging, host share-apply dispatch consent, ContractGen v2 schema validation for the extension-point lane, storage quotas, legacy state migration, desktop UI for unsandboxed grants and Windows/macOS qualification remain open · Owner: rook · Read next: [Module isolation](module-sandbox.md), [ADR index](adr/README.md), [Guest protocol](sandbox-protocol.md)

This is the cross-repository work plan for bringing the implementation in line with the
[module sandbox specification](module-sandbox.md), its [guest protocol](sandbox-protocol.md),
[performance requirements](sandbox-performance.md) and [platform profiles](sandbox-platforms.md).
Those documents remain the requirements; this page owns implementation ordering, proposed
contract choices, cut boundaries, owners and progress. [Current security behavior](security.md), [known gaps](known-gaps.md) and [application invariants](app-invariants.md) describe what ships today and the residual limits of the landed guest runtime.

## Audit baseline

The plan starts from these observed facts, not from an assumption that the sandbox already exists:

| Surface | Observed baseline |
|---|---|
| Official modules | Bundled release members (`library`, `library.local`, `sharing`, Linux-only `proton`) are protected release members and stay in-process and are not grant-eligible. Registry modules in `rook-modules`, `rook-games` and `accounts` are admitted by the signed official-add-on inventory/snapshot and placed by host policy `modules.placement` (`RL_MODULE_PLACEMENT`): `official-guest` (default — official with grants -> guest when the guest runtime is available, otherwise in-process; official without grants -> in-process; an explicit per-module unsandboxed grant overrides guest placement for that exact identity), `official-in-process` (official -> trusted in-process even with grants; a valid unsandboxed grant also authorizes an eligible publisher/third-party registry module in-process), `force-guest` (all official and publisher-registry modules must run guest; packages without grants are refused with no in-process fallback; unsandboxed grants are ignored). Publisher/third-party registry modules are guest-only by default, with the explicit per-module unsandboxed grant as the sole exception outside `force-guest`; guest placement is Linux x86-64 qualified only. On platforms without a guest runtime, `official-guest` resolves admitted official add-ons in-process, publisher/third-party modules require a valid unsandboxed grant or refuse with `module.placement.guest-unavailable`, and `force-guest` refuses grants-bearing modules with no in-process fallback. Every game module — official and third-party — uses one authoring/integration model (declarative commands/descriptors plus typed host-owned capabilities/operations) and the same code must pass guest registration/acceptance; official status changes admission/trust/placement only, never the module API surface. `sandbox.grants.json` is a signed capability declaration for guest execution, not a module-selected mode or authority grant; official packages are accepted with or without it. The dangerous per-module unsandboxed opt-in (`rl module unsandboxed plan|grant|revoke`, typed API) is implemented in backend/CLI/API; desktop UI wiring is pending. Sunrise, SS14, the HoYo family (Genshin, Honkai, HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale and DRG carry grants and guest tests; DRG's host-trusted package component (`drg-codec`) loads in-process with the trusted package (refused/skipped under `force-guest`); the independent `drg-mint` package contributes through `drg/integration@2` and follows its own placement policy |
| Passive CLI | `--version`, `--help`/`-h` (root/group/leaf), `module list`, `module show`, `module audit`, `module schema`, `library list|show`, shell `completion` script commands, `cache status`, default `status` and fresh-snapshot `completion complete` queries bypass product initialization. `status`, library and module inventory render host-published snapshots bound to the current catalog generation (`status`/library report unknown/stale when missing/expired; explicit `--refresh` is the live path); module list/show/audit never scan package roots. Help renders the command-surface snapshot or built-in root help, but the full 184-command packaged snapshot misses its 100 ms p95 budget (~140 ms quick) pending the planned CLI rewrite; a completion snapshot miss falls through to active composition. Remaining completion forms still compose the active host (`src/Re.Cli.App/Program.cs`, `PassiveCliRead.cs`, `CommandSurfaceReadModel.cs`, `ModuleInventoryReadModel.cs`, `ModuleInventoryPresentation.cs`) |
| Install/update/rollback/verify | Staged packages pass bounded data-only inspection (manifest, trust, revocation, ABI, entry metadata, dependencies and file tree) through `ModulePackageInspector`; no package code executes during a package mutation. The next startup places an admitted module in-process or in the guest runtime according to host placement policy; refused placements do not fall back in-process |
| Isolated execution | `ModuleExecution.Isolated`, `RL_MODULE_WORKER=1` and the self-hosted worker wrapper were removed in the Stage 3 cut; the manifest `execution` declaration is `in-process` only and placement is host-owned. The Linux x86-64 guest runtime includes the native `rook-sandbox` helper, managed `SandboxExecutor` with `ExecuteChannelAsync`, release-owned `Re.Sandbox.Worker` and `Re.Sandbox.ModuleWorker` bootstraps, strict framed channel, channel-bound broker session/ledger, noun-scoped grants with per-profile approval, host-call service bridge/capability proxies, command-mode helper confinement for guest process sessions, `tools/Re.SandboxProbe`, and the qualification harness; Windows/macOS have no qualified guest profile, so `official-guest` resolves admitted official add-ons in-process while publisher/third-party modules require a valid per-module unsandboxed grant or refuse with `module.placement.guest-unavailable`. Plain user scope refuses `sandbox.unavailable cgroup_controllers_missing cpu`; in a delegated systemd service (`Delegate=yes`, `DelegateSubgroup=supervisor`) both the static qualification probe and a real managed worker channel round-trip pass (`qualified`, 29 checks). Private procfs and read-only `/usr` loader roots are required for CoreCLR. Cgroup operations use held `O_NOFOLLOW` descriptors and `openat/mkdirat/unlinkat`; fresh p50 172.1 ms wall / 112.3 ms internal and fan-out 2/4/8 p50 175.2/183.8/240.8 ms under `scripts/bench-sandbox-worker.py`. Reserved workers remain deliberately absent pending measured idle/latency gate; guest module admission is open for Linux x86-64 modules with signed `sandbox.grants.json` where host placement policy selects the guest and per-profile approval is present |
| Discovery and storage | Internal canonical descriptor codec, file-tree/digest seal, protected release inventory generator/verifier, atomic catalog-generation store, bounded indexed descriptor pages and generation-bound observation storage exist with tests. Active startup/daemon reload publish data-only catalog generations when admitted manifests change; completion cache inputs use the catalog pointer instead of module-directory metadata when a generation exists; default `status`, `library list|show` and `--help` read host-owned read-model snapshots; active startup publishes the command-surface snapshot. Catalog-bound module list/show/audit projections are wired; runtime inventory enforcement, per-domain revocation sequencing and the shared durable policy epoch/ledger/coordinator are not yet wired |
| Experiments | `tools/Re.SandboxLab` is outside the solution and exercises the compiled fixture under bubblewrap namespaces only; [measured results](sandbox-lab.md#reference-experiment) are not a qualified platform profile |
| Reusable seams | Kernel capabilities/journal/content store, `SecretAliasBroker`, `ProcessSupervisor`/content deployment, `LaunchWorkflow`/`ApprovedStarter`, `ProviderRegistry` policy and the AOT completion helper exist, but need host-owned adapter/broker seams rather than exposure to guests |

The production budgets in [sandbox-performance.md](sandbox-performance.md#evidence-before-changing-the-sdk)
also remain unmet on passive commands. They are a gate for Stage 1, not a claim to adjust after
implementation.

## Proposed fixed choices for Stage 0

These are proposed defaults. Stage 0 records each as an ADR/contract constant before dependent
code lands; until then they are not shipped behavior.

| Topic | Proposed choice |
|---|---|
| Contract cut | One breaking cutover in Stage 3: `ModuleContract.Version` 4 → 5, manifest schema 5, package format 2 and signature v6. No legacy loading shims and no automatic migration of old roots, grants, trust or settings |
| Source of truth | Static canonical JSON descriptors and closed operation schemas are generated from build-time declarations. One schema produces C# host/client/handler code, WIT bindings and fixtures. Release members and guests share that generated contract and host validation path; no second rich in-process API |
| Release authority | The protected release inventory is generated into the verified launcher artifact, bound to the update-role key/release image, and is the sole exact-match authority for in-process release members. Manifest `distribution`, directory, prefix or publisher signature never grant that role. Inventory includes release id, RID, module id/version, descriptor digest, file tree, entry, dependencies, runner and policy versions |
| Package policy | External packages are guest-only. Data-only asset packages and module-owned data go through the same bounded data-only inspector/catalog as module packages; mixed package roles are refused. `kind: library`, generic broker hooks and dynamic runtime contributions are not added |
| Catalog and reads | A new store outside legacy `data/user-modules` and install roots holds immutable package revisions, catalog snapshots, read-model observations and dependency edges. Publication is atomic with a pointer swap and recovery; readers pin generations. Passive requests open only the catalog/read-model store, never `product.db`, jobs, vault, `PluginHost` or module loading |
| Read models | Host-owned observations carry origin, scope, generation, age and validation context. Queries show stale/unknown and never start providers. Refresh is an explicit operation; read models and caches are never authority for launch/apply |
| Execution | A native supervisor/helper (proposed Rust) owns Linux controls; a minimal release-owned worker bootstrap has no host composition, store or plugin host. Fresh worker per invocation; at most one unassigned reserved worker only after measured gate; dedicated inherited pipe pair with the [specified framing and bounds](sandbox-protocol.md#channel-and-lifetime) |
| Authority | Host-owned broker resolves the effective decision (export imports ∩ deployment/runtime/profile ceilings ∩ invocation scope ∩ delegation), issues opaque resource ids and single-use plan-bound approval tickets, checks data-flow labels, and maintains a policy epoch, operation ledger and cross-profile canonical lock order. Per-domain signed revocation metadata enforces sequence/watermark rules outside guest storage |
| Platform rollout | Linux x86-64 is the only execution qualification target for the first cutover. Passive catalog/read models work on every platform; Windows/macOS external executable modules report `sandbox.unavailable` until qualified (Windows LPAC/AppContainer + Job; macOS Virtualization.framework or a separately qualified component profile). This narrows the current feature support matrix explicitly |
| Contract process | Preserve the public SDK until Stages 1–2 have evidence. At Stage 3 use ADRs, script-regenerated contract locks/API baselines/test baselines and sequential repository gates; never hand-edit lock files or bypass `UPDATE_API_APPROVALS` guards |

## Stage plan and gates

| Stage | Deliverable | Exit gate | Status |
|---|---|---|---|
| 0 | Decisions, schemas, owners and finite model checks | ADRs, owners and canonical schema constants accepted; model checks cover inventory, descriptors, revocation domains, policy epoch and flow labels | done — ADRs 0003–0008, ownership/custody, finite checks and canonical schema ownership landed with the contract-5 cut |
| 1 | Passive data-only read path | Sentinel inert through all data/list/verify/update paths; zero forbidden work on passive commands; production and daemon budgets measured on the scale matrix; no guest dependency resolves | in progress — help, library, status, module list/show/audit and completion snapshot paths are passive and sentinel-inert; module inventory is catalog-bound; full 100-sample matrix recorded (module-list p95 97.8/93.1/102.4/173.8 ms at 1/11/101/1001 installed; module-show growth +4.3/+8.9 ms; status/completion/version/helper pass; `--help` still misses its 100 ms p95 budget at ~145 ms pending the CLI rewrite; `module audit` full listing 601.6 ms at 1001) |
| 2 | Confined execution prototype (Linux x86-64) | One runner passes the real qualification suite; fresh/reserved/broker/composition measurements recorded; no fallback when controls or profile are unavailable | in progress — hardened real helper passes delegated qualification (29 checks), hostile-guest stress (106 checks, concurrent floods, timeout/churn/cancel cycles), managed hostile .NET worker (137 checks), protocol fuzz (82 request + 68 channel cases) and crash/fencing matrix (60 cases, 558 checks); fresh p50 179.9 ms wall/118.4 ms internal and fan-out 2/4/8 p50 175.8/190.2/285.8 ms (20 samples, delegated systemd); no-exec seccomp bootstrap; broker session wires authority/approval/ledger to channel dispatch and fences failure/epoch changes; helper cgroup uses held `O_NOFOLLOW` descriptors; host root/executable path validation rejects symlink components; durable approval/plan/resource snapshot reloads under the shared policy lock; delegated-systemd CI job added; reserved workers deliberately disabled pending measured idle/latency gate; guest module runtime and per-profile grant approval wired, command-mode helper smoke added; remaining qualification work is Windows/macOS and command-mode JVM/tool coverage |
| 3 | Contract cutover and tooling | One generated fixture works through CLI/daemon/desktop; release-member and guest share the generated validation path; upgrade/disable/revocation/recovery/rollback proved; legacy entries refused | landed for contract 5 — schema IR/validator plus deterministic C#, WIT and Dart generators in `tools/Re.ContractGen`; package format 2, signature v6, schema 5 and contract 5 cutover landed with legacy surface removal, registry enforcement and thin SDK/testing split; schema-1 domain enrollment and schema-2 per-domain signed revocation verification plus release-inventory authority wired; shared `ModuleDescriptorCanonical` emitter links schema-IR descriptor generation, signing scripts and the launcher verifier over declarations, targets, routes, schemas, exports/imports/scopes, limits and file byte sizes; durable sandbox ledger/journal, policy epoch, approval/plan/resource snapshot and per-domain revocation watermark store landed with stale-epoch fencing; remaining proof is generated-fixture acceptance across CLI/daemon/desktop and qualified platforms |
| 4 | Capability-family migration | Each migrated family meets the evidence list in [Module isolation](module-sandbox.md#implementation-order-and-release-criteria); no direct privileged effects or rich state crosses the guest seam; release inventory shrinks | in progress — Sunrise, SS14, the HoYo family (Genshin, Honkai, HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale and DRG carry signed `sandbox.grants.json` and guest tests and run in guest workers under default placement; bounded HTTP streaming, per-dispatch path/process consent, confined process sessions, host-owned account session-file projection, import staging, host-proxied Java home inspection, atomic guest store, request-carried launch Arguments, generic `IExternalHandoff`, `ISelectedFileAccess`, host-held `usage: http` credential header injection, host-proxied `IAccountLaunchWorkflow` account material placeholders, forwarded share/server-browser(+join)/netplay/attachment/launch-extension contributions, and the generic bounded-JSON contract extension-point lane landed. Every game module — official and third-party — uses one authoring/integration model and must pass guest-runtime registration/acceptance; official status changes admission/trust/placement only, never the API surface. One signed official package carrying grants must run under both placements without a different codebase, and CI exercises both placements for grants-bearing official games; official packages without grants remain accepted in transition in-process only and are not `force-guest` eligible. Remaining: DRG's host-trusted package component (`drg-codec`) loads in-process with the trusted package (refused/skipped under `force-guest`); the independent `drg-mint` package follows its own placement policy; unsupported contribution families (`accountProvider`, `storeIntegration`, `daemonHandler`); large share payloads over the 64 KiB worker envelope; host share-apply dispatch-consent gap; selected-file relative CLI paths; ContractGen v2 schema validation for the extension-point lane; legacy CLR extension points reject in guests (`guest.legacy-extension-point`); in-flight storage/filesystem quota; legacy in-process SQLite state migration; background grant/refresh scheduling; desktop UI for unsandboxed grants |
| 5 | Additional qualified targets | Windows, macOS and component profiles pass the qualification suite separately; support matrix and emergency disable are updated | planned |

### Stage 0 — decisions before code

- Write ADRs for: descriptor/package format and release inventory; guest authority/coordinator and
  per-domain revocation; catalog generations/read models; and the Linux-first platform narrowing.
- Fix canonical descriptor/package constants and limits; add schema IR and canonical JSON rules to
  the contract ownership in `rook-core`.
- Extend [`sandbox-model.py`](../workspace/sandbox-model.py) with finite checks for release
  inventory exact match, descriptor vocabulary and bounds, revocation sequence/watermark, policy
  epoch and ledger lock order, data-flow labels and plan-bound approval tickets.
- Record owners and custody for the protected release inventory under the update role, namespace
  enrollment/publisher keys, shared policy epoch/ledger/cross-profile locks, and revocation
  domains. These are current specification gaps, not implementation details to leave implicit.
- Reconcile specification edges before schema generation: asset packages share the bounded
  inspector, development-profile rules stay explicit, dynamic provider feeds become cataloged
  snapshots, and accepted decisions in [provider-roadmap.md](../workspace/provider-roadmap.md) and
  [friction](../workspace/friction/INDEX.md) stay preserved.
- Keep public SDK, manifest and package formats unchanged in this stage.

### Stage 1 — Passive data-only read path

- Add the internal descriptor model/canonical JSON emitter for the four base modules and test
  fixtures. Public authoring SDK generation waits for Stage 3.
- Implement one bounded data-only inspector for manifests/descriptors, archives, PE metadata,
  file trees, dependencies, digests, signatures and revocation checks. Use it in install, update,
  rollback, verify, `module check`, registry and startup paths; remove production loading from
  package validation. Keep decoder/archive limits and canonical signed JSON rules from the
  specification.
- Generate and embed the protected release inventory into the launcher/base artifact; bind it to
  the update role and release image. Replace hardcoded base module ids in packaging/gate checks
  with the generated inventory. Only exact inventory matches may receive a release-member role;
  external packages remain inert/closed.
- Add the new catalog/read-model store outside legacy roots: immutable revisions, dependency and
  conflict graph, atomic generation publication with pointer swap/journal/recovery, pinned
  readers, distinct schema/protocol versions and daemon generation matching. Refuse overlapping
  legacy/new roots and never copy old grants, trust, settings or profile state into the new store.
- Split launcher startup so passive commands use a minimal reader before product store, jobs,
  vault, plugin host, workflows or loader exist. Serve static surface and indexed catalog pages
  from the current generation for help, completion, list, status and library.
- Add host-owned read-model observations with origin/scope/generation/age/validation and explicit
  refresh operations. A passive query returns stale/unknown without launching providers; action
  paths validate freshness separately.
- Derive the completion snapshot from the catalog generation, not live composition or directory
  metadata. Keep `rl-complete` as the AOT helper and prove its no-argument path stays minimal.
- Add the sentinel package/fixtures (static constructor, entry point or handler that would act),
  forbidden-work instrumentation and production benchmark matrix from 0 through 1,000 descriptors
  on one-shot CLI and daemon. Measure startup/store/assembly/module/network/DB work as well as
  latency and memory; if budgets miss, record evidence and revise the plan explicitly.
- External admission and execution remain closed in Stage 1.

### Stage 2 — Confined execution prototype

- Build the native supervisor/profile seam in `Re.Platform.Local` (with the native helper built
  and shipped as an artifact) for Linux x86-64. Implement and verify namespaces, private
  read-only runtime/package view, minimal environment, no inherited descriptors/credentials,
  capability drop, no-new-privileges, Landlock ABI/rights checks, architecture-specific seccomp
  allowlist, W^X mapping proof or AOT/non-JIT worker, cgroup v2 subtree limits, diagnostics
  disable/socket absence, cancellation, teardown and reap. Unavailable/missing controls return a
  typed `sandbox.unavailable` reason; never silently run without them.
- Add the minimal release-owned worker bootstrap and dedicated framed channel: version/profile
  handshake, descriptor hash check, strict framing and bounds before allocation, one terminal
  result, cancellation/close/reap, no host reflection, no product store, no plugin host. Use a
  fresh worker per invocation; do not pool exposed workers.
- Define the host seam `Inspect`/`Invoke`/`Request` and broker skeleton with channel/principal
  binding, effective scopes, opaque resource ids, data-flow labels, single-use approval ticket,
  durable operation ledger, policy epoch and canonical cross-profile lock order. Reuse existing
  kernel capability/content/process/vault/launch primitives through host-owned adapters; do not
  expose their raw objects or credentials.
- Implement the prototype operations through the real runner and broker: constrained sorter,
  bounded metadata preview, real managed dependency tree, provider fan-out groups 2/4/8 on idle
  and two-CPU runs, C# codec/schema validation, and a component/Wasmtime evaluation (Rust/C
  runner if C# host tooling remains incomplete).
- Add the real qualification suite with canary/denial/escape checks, W^X, diagnostic socket, fd
  leaks, malformed frames, hostile archives, cancellation, crash/teardown and unavailable-profile
  probes. Record report artifacts; fixture gates check deterministic invariants, not wall-clock
  thresholds.
- Keep external admission closed and keep Windows/macOS executable modules disabled.

### Stage 3 — Contract cutover, SDK and tooling

Read-only cutover inventory (2026-12-16) found these coupling facts that the breaking train
must handle together: `ModuleContract.Version` is defined in `rook/src/Re.Module.Contracts/
ModuleContracts.cs:21` (not `rook-core`); all 29 official manifests are schema `1` or `3` with
`minHostApi: 4`; package format 2 has no existing constant or field (packages are `.tar.gz` with
`module.json` plus schema-1 `provenance.json`); signature v5 canonical text is duplicated in
`ModuleTrust.cs` and shell signing/check scripts; `ModuleReleaseInventory` is generated/verified
only by tools/tests, is not enforced by the loader, and lacks runner/policy/dependency fields;
`build-registry.py` is copied byte-for-byte in three repositories; `Re.Module.Sdk` currently
bundles host/runtime implementations rather than being a thin guest package; and
`Re.Module.Dev` hardcodes schema 1–4, execution modes and old authoring strings. No half-cut
shim may be introduced; all are in scope of the one coordinated cut.

- Execute one coordinated breaking train across the managed repositories: bump
  `ModuleContract.Version` to 5, manifest schema 5/package format 2/signature v6, remove
  the legacy `IModuleBuilder`/`ILauncherModule.Register` public authoring path (replaced by descriptor-first `Configure` configuration),
  `ModuleExecution.Isolated` and the self-hosted worker protocol.
- Build the schema-first generator: canonical schema IR to C# descriptors/handlers/clients/
  dispatchers and WIT bindings. Extend analyzers/devkit/templates/audit for closed
  schemas, bounds/digests, no reflection/CLR/ambient generic lookup or dynamic registration.
- Split `Re.Module.Sdk` into the thin guest authoring package without host implementation. Replace
  `Re.Module.Testing`/`ModuleTestHost` with a generated dispatcher and deterministic test broker,
  and migrate every test project that references it to the generated path.
- Make release-member adapters and guests use the same generated handler interface and host
  validation path. Map existing extension points/provider registries onto static descriptor-backed
  points; preserve owner/conflict/priority/trust policy; `InProcessOnly` points remain host
  generation-scoped. Guests get only per-invocation typed operations and opaque resource ids.
- Cut registry and package tooling to format 2: canonical descriptors and index agreement,
  namespace/publisher key enrollment, per-domain signed revocation metadata with
  sequence/issue/expiry and persisted watermark, release-inventory binding, refusal of legacy
  entries, and one shared data-only inspector for module/asset packages. Update signing, packing,
  registry quality and release gates.
- Implement durable launch/approval ledger rules: prepare/freeze/approve/commit, plan-digest
  tickets, step claims, journal recovery, stable reason codes and redacted audit. No guest,
  fetch, update or recovery may execute between approve and commit.
- Update public documentation that currently describes trusted in-process behavior
  (`security.md`, `architecture.md`, `module-sdk.md`, `module-schema.md`, `known-gaps.md`,
  compatibility/support matrices and protocol schema files) in the same cut, and record the
  contract decision in ADRs. Regenerate API baselines and contract locks with the repository
  scripts; never hand-edit them or skip the gate.
- Prove one generated fixture through CLI, daemon and desktop, plus upgrade, disable, revocation,
  recovery and rollback before opening external admission.

### Stage 4 — Capability-family migration

Design host-owned seams for the highest-risk families first (accounts/vault, process/launch,
content/deploy, netplay/sharing) so low-risk migrations do not freeze the wrong DTOs. Migrate in
capability layers, not mechanically by module:

1. Static surface and read models for all 29 official modules: commands, settings/forms, game
   cards and passive library/recipe/status views. Move the 333 embedded recipe packs (314
   generated plus 19 curated, 412 games) into build-time catalog/descriptor data instead of
   parsing in `Register`; replace dynamic command sources/status providers with catalog snapshots
   and explicit refresh operations.
2. Pure computations and provider chains: content sort, Steam/IGDB/SteamGridDB metadata, import
   scanners, Proton compatibility and artwork/catalog reads. Host owns caches/files and executes
   operations; existing provider ownership/priority/conflict policy remains.
3. Content, deployment and loaders: package sources, loader families, `LoaderFamily.Map`/
   `ActivationWrites` callbacks, archive/rule/index tasks, native engine helpers, game-instance
   roots, filesystem writes and recovery move behind host kernel/broker handles. Guests return
   typed drafts/plans/results only.
4. Accounts, vault and authentication: host owns OAuth/device exchange, refresh, recipient-bound
   secret use and session lifecycle. Guest APIs expose challenge/draft/status/resource ids only;
   raw credentials, tokens, account stores and `AccountSessionLease`/`ScopedSecretVault` never
   cross the seam. Keep Hytale/SS14/offline/dev fixtures explicit.
5. Launch, process supervision, external handoff and store integrations: move `LaunchWorkflow`,
   gates, `ILaunchExtension`/`IStoreIntegration`, direct `Process.Start`/handoff paths behind
   host-owned prepare/freeze/approve/commit operations; hooks never receive secrets and guests
   cannot start processes or alter launch specs.
6. Netplay, sharing and daemon jobs: host owns sockets/relay/control tokens, session persistence,
   resumable jobs, enqueue/cancel and periodic synchronization. Guests provide typed codecs,
   invitations/status and drafts; sharing capture/apply/storage stays host-owned.
7. Game and registry-provider modules: migrate all game modules/providers and remove direct
   service, network, filesystem, process and secret access from module code. `Re.Kernel` stays
   domain-neutral; no game-specific branches enter shared launcher code. Shrink the protected
   release inventory to the minimum; bundled base features either become guests or compile as
   host-owned workflows with descriptors.
8. For each family run the evidence suite: inert package inspection, offline library read,
   store handoff, managed game through exit, every privileged operation, interrupted/cancelled
   steps, mid-flight revocation, no host reflection and no test-host bypass. Publish only
   first-party packages that fit the qualified profile; Windows/macOS stay limited until Stage 5.

### Stage 5 — Additional qualified targets

- Qualify Windows LPAC/AppContainer with a non-breakaway Job Object, handle inheritance rules,
  capability/registry/diagnostic checks, limits and cleanup.
- Qualify macOS through Virtualization.framework or a separately reviewed non-JIT component
  policy; check entitlements, container lifetime, resource limits and host access boundaries.
- Evaluate and qualify a pinned Wasmtime component runner (Rust/C host runner if C# WIT host
  tooling remains incomplete) with backend policy, store/build limits, epoch/kill cancellation,
  fresh stores and patch requalification.
- Each target gets its own profile, qualification report, explicit unavailable/disable path and
  support-matrix entry; an engine compromise inherits only that profile's residual protections.

## Repository ownership during implementation

| Repository | Primary deliverables |
|---|---|
| `rook-core` | Contract version/canon, descriptor/schema IR and generated contract constants, ABI baselines/locks and contract ADRs |
| `rook` | Descriptor/inspector/catalog/read-model modules, protected release inventory generation, launcher passive split, host broker/authority/coordinator, `Re.Platform.Local` sandbox/native supervisor, `Re.Sandbox.Worker` bootstrap, `tools/Re.SandboxProbe`, `tools/Re.ContractGen`, SDK/analyzers/testing packages, protocol/codec/dispatcher and gates |
| `rook-modules` | 13 provider/data modules migrated to descriptors and host-owned effects; build-time recipe-pack catalog and tests |
| `rook-games` | 11 game modules (DRG carries `drg-codec` as an in-package host-trusted component; `drg-mint` is an independent optional package) migrated to descriptors/read models, host-owned content/process/network effects and contract helpers; module tests and package drop |
| `rook-registry` | Format 2 indexes/descriptors, namespace enrollment, revocation sequence/watermark, registry tools/quality gates and signed-release update |
| `rook-devkit` | Generator use, template/skill/onboarding updates, diagnostics and fixture packaging guidance |
| `apps/desktop` | Future C# desktop client over the typed application API and daemon client; generated read models/contracts from catalog generations, passive refresh/age UX, generation/attach protocol updates and stale-view tests |
| `libs/ReLib` | Only if a generated SDK/ABI consumer needs adaptation; otherwise unchanged |

## Working tracker

- **Stage 0:** in progress. Decisions are recorded as accepted [ADRs 0003–0008](adr/README.md)
  and `workspace/sandbox-model.py` checks descriptors, release inventory roles/digests,
  revocation-domain sequences/watermarks, policy epochs/ledger/tickets and data-flow labels.
  `key-custody.md` records the proposed oversight custody for the inventory under the existing
  update-role, registry-role namespace enrollment, offline per-domain revocation metadata and
  host-local policy/ledger storage; no new signing role is introduced. Canonical contract
  ownership and schema generated constants remain to land with the Stage 3 cut.
- **Cut 1a/1b (landed, verified):** internal canonical `ModuleDescriptor` codec with sorted
  declaration lists and digest; `ModuleFileTree` seal; `ModulePackageInspector` combining
  trust/revocation/ABI/entry metadata/dependency/tree checks; install, update, rollback, verify
  and registry staging use it without executing package code; `ModuleReleaseInventory`
  generation/exact-match plus `tools/Re.ReleaseInventory` packaging generation/verification and
  gate smoke; immutable `ModuleCatalogStore` generations with pinned readers and recovery;
  passive `rl module list`/`show`/`audit`/`schema`, shell completion scripts, `cache status` and
  default `status` paths before product store setup. Active startup/daemon reload publish catalog
  generations when admitted descriptors change; completion cache freshness follows the catalog
  pointer once a generation exists. No public ABI/package-format change and no guest admission.
  Gate-built Linux x64 passive `module list` measured p50 124.3 ms / p95 149.7 ms (100 samples
  after 5 warm-ups), still above the 100 ms first-50-modules target; new passive status/read-model
  paths are not in timing matrix yet.
- **Published-artifact finding (fixed):** the gate-built single-file `rl` used to
  extract `libSkiaSharp.so` and `libe_sqlite3.so` into `$HOME/.net/rl/<hash>/` on a fresh profile
  even for passive commands. The Linux/Windows publish profiles now keep those native libraries
  unextracted beside the launcher, release archives/install checks carry them, the relocated
  updater copies them beside its own process, and the gate smoke asserts passive commands create
  no `$HOME/.net` directory. The private runtime/apphost step remains for the isolated guest
  runtime, not the trusted launcher.
- **Cut 1c (landed, verified):** passive `module schema` and shell `completion bash|zsh|fish|powershell`
  scripts route before product setup; native libraries travel beside the launcher, relocated
  updater copies them, and gate smoke asserts passive commands create no `$HOME/.net`.
- **Cut 1d (landed; selected tests green):** `ModuleCatalogReadModels` exposes bounded descriptor
  pages and generation-bound observation storage under the catalog root, with
  fresh/stale/unknown/corrupt states and no provider callbacks. `PlatformStatusReadModel*` stores
  a bounded atomic host-owned status snapshot; default `rl status` renders from the snapshot
  without `product.db`/module loading, explicit `rl status --refresh` active-publishes it.
  Selected checks: 7 module read-model tests, 48 passive/status CLI regression cases (`status
  --refresh` routes active). Full launcher gate green at 2400 passed / 0 skipped.
- **Cut 2a/2b/2c (prototype landed; selected tests and helper build green; not qualified):** Linux
  x86-64 host probe/planner; internal `Re.Host.Sandbox` strict framed channel + effective-scope
  broker/approval-ticket/ledger skeleton (19 tests); managed `SandboxExecutor` +
  `SandboxHelperLocator` with fail-closed typed refusals and fake-helper lifecycle tests (27
  platform sandbox tests including probe/planner); Rust `tools/rook-sandbox` helper (21 tests)
  enforcing namespaces, mount root, Landlock, seccomp, cgroup, capabilities and rlimits in
  prototype form; Linux package builds and ships it as `native/rook-sandbox`, and gate smoke
  checks the archived helper is executable. All controllers
  and tests pass individually, but no qualification suite, real worker bootstrap/channel wiring,
  managed runtime timing, or platform claim exists; seccomp currently permits initial `execve`
  and guest re-exec remains a documented prototype gap. Do not open module admission on this
  evidence.
- **Cut 1e (landed; selected tests green):** `CompletionQueryFastPath` answers direct
  `rl completion complete -- <line>` from a fresh completion snapshot before product setup
  without shelling out or writing files; a miss falls through to active composition. Selected
  completion/passive CLI filter: 44 passed, 0 skipped; full launcher gate at 2457 passed /
  0 skipped. Also measured the gate-built Linux x64
  artifact: `status` p50 79.0 ms (within 150 ms), `module list` p50 123.9 ms and active `--help`
  p50 217.2 ms (both miss 100 ms; see [performance](sandbox-performance.md)).
- **Cut 2d (harness landed; real qualified run recorded):** `scripts/check-sandbox-qualification.sh`
  plus static probe fixture builds the real helper and probe, checks isolation canaries, timeout/
  cancel and leftovers, and writes a JSON report. In a plain shell scope this host exits 3 with
  typed `sandbox.unavailable cgroup_controllers_missing cpu` (fail-closed). Inside a transient
  delegated service (`systemd-run --user --wait --pipe --property=Delegate=yes
  --property=DelegateSubgroup=supervisor -- scripts/check-sandbox-qualification.sh --no-build`)
  the harness exits 0 `qualified`: all filesystem/scratch/network/mount/fork/env/fd canaries,
  timeout control, SIGTERM cancel control (exit 137, helper self-removes cgroup) and cleanup
  pass; probe runs in 15 ms. `LinuxSandboxHostProbe`/planner now select the delegated
  empty-process parent, and the real-host probe/plan tests pass in that scope. Still missing:
  minimal worker bootstrap + framed channel wiring, fresh/reserved/fan-out runtime measurements,
  guest re-exec denial (seccomp still permits initial `execve`), and CI qualification job.
- **Cut 1f (passive help/library/module-surface slices landed; selected tests green):**
  `CommandSurfaceReadModel` snapshots static command declarations from active composition and
  renders root/group/leaf `--help` passively from the snapshot (built-in root fallback without
  one); packaging captures a base `catalog/v1/read-models/command-surface.json` seed so a fresh
  profile gets the real manual without active composition (full launcher gate 2493 passed /
  0 skipped); `PassiveLibraryRead` renders `library list|show` from a bounded host-owned snapshot
  published by active library builds, preserving filters/sort/limit and JSON payload shapes;
  default `status --refresh` and `library --refresh` are explicit live paths. `scripts/
  check-passive-zero-work.sh` (sentinel module initializer/entry/Register exit 97) passed with
  all passive commands inert and active `status --refresh` tripping it; 62 selected CLI tests
  passed. Quick passive matrix (20 samples/3 warm-ups): `--help` 61.7/68.5 ms p50/p95, `status`
  78.2/81.5, `completion complete` 63.8/75.5, `rl-complete` 4.7/5.0 pass; `module list`
  115.8/123.1 at 1 installed and 134.2/155.9 at 51 installed missed 100 ms. The direct host-owned
  `module list/show/audit` reader (`RespectAdapter.RenderPassiveResultAsync`) then removed plugin
  host/Respect composition: re-measured `module list` 96.9/105.0 ms at 1 installed and
  103.1/109.4 ms at 51 (peak RSS 80.8–86.3 MiB), a 19–30 ms improvement but p95 still ~5–9 ms
  above the 100 ms target; `module show` 98.8/105.3 at 51. The remaining gap is process/runtime
  startup plus catalog/trust work; full 100-sample scale matrix remains.
- **Cut 2e (managed worker/channel prototype qualified on delegated host; selected tests
  green):** `Re.Sandbox.Worker` links only shared framing/no-exec/bootstrap source, references no
  host/product/module project, installs a nested seccomp filter denying `execve`/`execveat`, and
  round-trips `worker.echo@1:6869` through the native helper with strict channel framing (`tools/
  Re.SandboxProbe` reports `qualified`; internal duration 107–130 ms). The helper request reader
  stops at `cgroup-parent` and preserves trailing channel bytes; mounts a fresh procfs in the
  private PID namespace and `/usr` loader roots plus `/lib`/`/lib64` aliases so glibc CoreCLR
  starts under the production 256 MiB profile. Rust helper tests 24, platform sandbox tests 38,
  host channel tests 19 passed. `scripts/bench-sandbox-worker.py` recorded fresh wall p50 186 ms /
  internal 121 ms and fan-out 2/4/8 wall p50 175/185/258 ms. Still not wired to module admission;
  broker–channel binding, reserved-worker measurements and a delegated-systemd CI job pending.
- **Cut 3a (tooling foundation landed; selected tests green):** `tools/Re.ContractGen` defines
  a versioned closed schema IR (`schemaVersion: 1`), strict validation, canonical digest and
  deterministic C# DTO/JsonSerializerContext/handler-dispatch generation plus WIT and Dart
  payload generation (63 tests); generated C# now includes `ContractValidator` methods enforcing
  null, integer range, string/byte length, list count and nested record bounds for both handler
  input and output before serialization. Sample fixture only; no public SDK/API/package format
  changed.
- **Cut 1g (catalog-bound module inventory landed; full gate 2499 passed / 0 skipped):**
  `ModuleInventoryReadModel` publishes a bounded catalog-generation-bound snapshot on active
  startup/daemon reload and packaging seeds the full `catalog/v1` set; `PassiveCliRead` renders
  `module list/show/audit` from that snapshot without opening product state, plugin host, module
  roots or trust files (bundle fallback rebases paths to the installed launcher and profile).
  `RespectAdapter` passive direct results now emit the same outer machine envelope as active CLI.
  Zero-work sentinel check passes (catalog seed verified unchanged; active `status --refresh`
  trips sentinel exit 97); `module-list` quick p50/p95 is 88.8/93.6 ms at 2 installed,
  93.6/99.2 at 11, 95.4/101.7 at 101, 172.6/188.4 at 1001; module-show growth is +1.2/+8.4 ms.
  Quick full matrix exposed a CLI-only `--help` miss with the 184-command snapshot (139–164 ms p95)
  and module audit scale cost (625 ms p95 at 1001); per user direction the CLI is slated for a
  rewrite, so no bespoke help cache was kept. Full 100-sample matrix (5 warm-ups, 44 cells,
  `artifacts/passive-cli-full.json`) confirms: `--version` 40.5–42.0 ms p50 (p95 46.7–48.3);
  `help` 143.9–146.3 ms p95 (miss); `module list` p50/p95 88.2/97.8, 86.7/93.1, 95.6/102.4,
  164.5/173.8 ms; `module show` growth +4.3/+8.9 ms; `module audit` 566.9/601.6 ms at 1001;
  `status` 75.8–77.5/82.1–85.8 ms; completion 50.9–51.4/55.0–57.6 ms and snapshot
  62.1–65.5/68.0–71.0 ms; helper 4.2–4.5/4.6–5.1 ms; zero-work sentinel check remains green.
  Full matrix records four `--help` misses; no other passive budget misses.
- **Cut 2f (broker-channel binding, cgroup hardening and CI qualification job landed; full gate
  2499 passed / 0 skipped):** `SandboxBrokerSession` requires approval tickets, evaluates authority
  intersection, binds handshake invocation/session/profile, records ledger intent before dispatch,
  abandons failures/cancels/protocol/epoch changes as indeterminate and never redispatches;
  `SandboxWorkerBridge`/`SandboxBrokerWorkerDispatcher` map the real channel execution result.
  Rust helper cgroup operations now use held `O_NOFOLLOW|O_DIRECTORY` descriptors with
  `mkdirat/openat/unlinkat` and retry cleanup; Rust tests 24, platform bridge/channel tests and
  host broker-session tests pass; delegated qualification report `qualified` with 29 checks.
  A refreshed delegated-systemd run of `scripts/bench-sandbox-worker.py` recorded fresh p50
  179.9 ms wall / 118.4 ms internal (p95 188.1/126.1), fan-out 2/4/8 wall p50
  175.8/190.2/285.8 ms. `ci.yml` adds a fail-closed `sandbox-qualification` job. Reserved
  workers remain absent by decision until idle cost and reserved-overhead evidence exist.
- **Cut 3b (pre-cut package/signature foundation; targeted tests green):** `ModuleManifest`
  declares package format 2 and refuses unsupported explicit values; JSON Schema and schema
  checks include `packageFormat`, the signature-version 6 enum value and the v6 signed-file
  byte-size requirement. `ModuleSignaturePayload` version 6 (`rook.module.descriptor.v6`) is
  emitted by one shared `ModuleDescriptorCanonical` codec linked into `tools/Re.ContractGen`;
  there is no hand-built signing JSON or jq copy. The canonical descriptor binds publisher,
  descriptor identity, version, entry digest, host API, package format 2, declarations,
  dependency graph, command roots, games, platforms, targets, schema references/digests, routes,
  exports/imports/scopes/limits, descriptor limits and every covered file path, byte size and
  SHA-256. `tools/Re.ContractGen generate descriptor` emits the checked-in
  `fixture-module.descriptor.json` from `fixture-module.schema.json`; `signing-payload` and
  `scripts/sign-module.sh --v6` use the same emitter; `scripts/check-module-signing.sh`
  verifies both v5 and v6 payloads plus tamper refusal. Tests cover canonical determinism,
  field coverage, descriptor bounds/closed-shape refusal, generated fixture roundtrip, shell
  signing payload parity with `ModuleSignaturePayload`, and missing/mismatched v6 file sizes
  (84 ContractGen tests and the focused Re.Modules signature/manifest tests pass;
  `check-module-schema.sh`, `check-module-signing.sh` and `check-trust-anchors.sh` pass).
  `module pack` emits v6 while older versions remain accepted until the coordinated cut.
  `ModuleContract.Version` 5, manifest schema 5 exactness, removal of legacy v1-v5 payload paths
  and authoring/isolated worker paths, registry format 2 enforcement, loader consumption and
  external verification of generated descriptors, and the SDK/testing split remain pending for
  the one coordinated Stage 3 cut.
- **Cut 2g/3c (durable ledger, epoch and locked claim foundation; selected host tests green):**
  `SandboxFileOperationLedger` persists claims, step states and operation bindings as bounded
  atomic JSON, reloads malformed or contradictory state fail-closed, and
  `SandboxFileOperationJournal` appends bounded flushed intent/success/indeterminate records;
  `SandboxFilePolicyEpochStore` serializes read/increment/atomic-write and `ExecuteLocked`
  sections under a process-exclusive sibling lock file; `SandboxBroker` refreshes and claims/
  completes resources, approval tickets and claims under that lock, starts the worker dispatch
  callback before releasing it, and fences stale epochs into indeterminate/no-success even
  without the session wrapper. Added `PreparePlan`/`FreezePlan`/`ApprovePlan` staged plan
  lifecycle: opaque handles, freeze/approve state checks, plan-binding and expiry validation,
  and commit-on-ticket-consumption/claim; `SandboxFileApprovalStore` persists resources,
  single-use approval tickets and staged plans as a bounded atomic snapshot, reloads under the
  shared policy lock before each mutation and fails closed on malformed or inconsistent state
  (host sandbox tests: 38 passed, including reload, replay refusal, stale epoch after reload,
  corruption and two live brokers sharing the refreshed ledger and approval snapshot under the
  policy lock). Full CLI/daemon coordinator reuse and module admission wiring remain open; the
  process lock is not yet used by production admission.
- **Cut 3c (sandbox authority foundations; targeted tests green):** `SandboxRevocationState`
  persists per-domain revocation watermarks as strict bounded atomic JSON under a host-owned
  root, with stable `revocation.*` refusal codes, monotonic sequence/idempotence, rollback,
  digest-change, clock-skew, expiry/no-grace and deployment-deadline checks; state is keyed only
  by trust domain so profiles share one sequence. `SandboxDomainLockCoordinator` acquires
  distinct domains in canonical ascending ordinal order with bounded file locks and reverses
  partial failures. Host sandbox tests pass (49, including 11 revocation/lock tests). The
  protected release inventory moves to schema 2 with policy version, explicit
  host/guest/data roles, managed/data runner, transitive dependency pins, canonical v6
  descriptor digest and strict exact-field/canonical/bounds validation; `ModuleReleaseAuthority`
  binds one verified inventory to its release root, checks exact content plus physical origin
  containment, and reserves non-host or mismatched ids so copies cannot substitute. The
  `Re.ReleaseInventory` build/verify CLI is updated; 19 focused and 186 full `Re.Modules.Tests`
  pass. The optional `LauncherModuleLoader` release-authority seam refuses unlisted, non-host,
  mismatched, outside-root and duplicate exact directories before dedupe, ordering, snapshot
  lookup or CLR probing (7 focused tests). Schema-1 domain enrollment and schema-2 per-domain
  signed revocation metadata enforce strict canonical JSON, non-overlapping namespace ownership,
  signer/key fingerprint binding, entry ordering/namespace membership, unsigned-body digest,
  ECDSA P-256 signatures over the `rook.module.revocation.v2\n` prefix, and explicit skew plus
  deployment-deadline expiry with no grace (9 focused tests).
  `ModuleRevocationV2AdmissionGate` consumes cryptographically verified enrollment/revocation
  evidence, rejects conflicting same-sequence documents, rechecks enrollment/document
  timeliness, matches exact or wildcard id/version/digest entries, fails closed when a
  digest-specific revocation cannot be evaluated without a package digest, and is wired as an
  optional `LauncherModuleLoader` admission seam before dedupe, ordering, snapshot lookup or
  CLR probing (3 focused tests; full modules tests: 205). `SandboxBrokerRevocationCoordinator`
  advances the profile policy epoch under the domain lock; a held dispatch gate serializes
  revocation and fences the in-flight claim to indeterminate (host sandbox tests: 53, including
  15 revocation/coordinator tests). Live-admission composition of the verified revocation feed
  and the coordinated contract cut remain open; no CLI/GUI files were edited. Native helper host-path validation now rejects
  symlinked ancestors (Cargo tests: 26 passed; delegated qualification: `qualified`, 29 checks).
- **Cut 2f (data-flow labels and path hardening; targeted tests green):** the host broker session
  enforces model-aligned public/private/secret labels with union taint, downgrade, secret
  boundary, mode, sink and missing-label refusals; taint persists across session calls and
  concurrent session calls are refused without holding a host lock across dispatch (host
  sandbox tests: 58, including 5 flow tests). One-edge delegated authority handles are
  parent-budget/deadline-bound, restricted to one selected operation/resource, intersected with
  child grants, reject cycles/depth and reuse, and are fenced by expiry, budget, explicit
  revocation, ancestor revocation and policy epoch (host sandbox tests: 68). Session flow taint,
  resource flow labels and delegation handles, budgets and revocation persist in approval
  snapshot schema 2 and reload under the policy lock; a second in-flight call for the same live
  session id is refused without holding a host lock across dispatch. Operation flow labels are
  captured at claim time and persist in durable ledger entries and journal records (ledger
  schema 2). Managed launch planning now rejects symlink components and `/proc`, `/sys`,
  `/dev`, `/run`, `/var/run` descendants alongside the native helper (Cargo tests: 26 passed;
  planner tests: 10 passed; delegated qualification: `qualified`, 29 checks). Durable bounded
  checkpoint/continuation storage (`SandboxFileCheckpointStore`) records source identity,
  invocation/session/principal/profile binding, flow labels, policy epoch and expiry; strict
  canonical validation rejects stale epochs, downgraded labels, non-fresh continuations,
  duplicate continuation links and malformed or oversized documents (checkpoint store tests:
  6 passed). The broker composes checkpoint/continuation records under the policy lock: recording
  joins session taint and resource labels, issues a single-use fresh-invocation continuation only
  after authority and label rechecks, enforces expiry/epoch/revocation and reloads file-backed
  state across brokers (4 broker tests; host sandbox tests now include 10 checkpoint tests).
  `tools/Re.SandboxProbe harness` drives the durable broker/ledger/channel in a separate OS
  process so tests can SIGKILL it at an arbitrary dispatch point; the next process recovers the
  unfinished intent as `Indeterminate`, refuses replay, and the helper/worker process tree exits
  when the host channel closes. Process tests cover cross-process idempotence, repeated kills,
  and concurrent fan-out through real pipes and child processes (4 tests; full platform tests
  below). The real-helper hostile-guest harness compiles static fixtures and runs them under a
  delegated systemd service: 106 emitted checks cover host file/root-proc escapes (`/proc/1`
  is the guest's own PID 1 and no foreign PIDs are visible), runtime/outside writes, symlink
  creation/read, link/rename, `openat2` beneath/in-root confinement, `renameat2`/`linkat`,
  mount/unshare/fsopen, sockets and fd passing, fork/clone/clone3, ptrace/process_vm,
  pidfd/kill(1,0), chroot, io_uring/aio, BPF/perf/userfaultfd/keys, module/kexec/ioctl paths,
  mknod/memfd/W^X, fd/env/capability/securebits/rlimit state and scratch bounds; 4x4 concurrent
  output floods, timeout kills, filesystem-churn kills and cancel rounds reap helper process
  groups with no cgroup leftovers or host-canary changes (`artifacts/sandbox-hostile.json`,
  outcome `qualified`, ~4.7 s). The harness exposed that Linux resets `PR_SET_DUMPABLE` across
  exec; the release-owned worker bootstrap now reapplies it in `SandboxNoExecSeccomp.Install`.
  It is a native hostile fixture, not yet a managed module assembly; composition of verified
  external revocation metadata into module admission remains for the coordinated seam.
- **Cut 2g (blind adversarial expansion and real-process durability fixes):** three disjoint
  fuzz/process harnesses run through real helpers and real OS processes. The protocol fuzzer
  (`scripts/check-sandbox-protocol-fuzz.sh`) qualified 82 malformed launch-request cases plus 68
  framed-channel/fake-worker cases (10.4 s). The managed hostile worker
  (`scripts/fixtures/hostile-worker`, `scripts/check-sandbox-hostile-worker.sh`) qualified 137
  attacks inside a real .NET worker through the real helper, plus stdout-corruption, exception,
  cancellation and timeout scenarios (36.6 s full run). The crash/fencing matrix
  (`tools/Re.SandboxCrashProbe`, `scripts/check-sandbox-crash-matrix.sh`) passed 60/60 cases and
  558 checks with real SIGKILLs, concurrent process races, torn-file torture and clean teardown;
  it found and forced fixes for durable single-use approval-ticket consumption before ledger
  claim/journal intent, and fail-closed journal validation before recovery/operation mutation.
  `SandboxExecutor` also removes the killed helper's `rook-sandbox-<pid>` child cgroup after
  timeout/cancel/protocol kills (hostile-worker timeout and cancellation rounds leave none).
  Host sandbox tests: 78 passed. All reports are uploaded by the sandbox-qualification CI job.
- **Release hardening (landed):** production guest modules (Sunrise, SS14, the HoYo family
  (Genshin, Honkai, HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale and DRG) carry signed
  `sandbox.grants.json` and guest tests and execute through the Linux x86-64 helper/module-worker
  path with per-profile grant approval under host placement policy; DRG's `drg-codec` host-trusted
  component travels inside the single `drg` package and runs in-process with the trusted package
  (refused/skipped under `force-guest`); the independent optional `drg-mint` package contributes
  through `drg/integration@2` and follows its own identity's placement policy; protected release members stay in-process and are not
  grant-eligible; official packages are accepted with or without grants (without grants they are
  accepted in transition in-process only and are not force-guest eligible); on platforms without a
  guest runtime, `official-guest` resolves admitted official add-ons in-process, publisher/
  third-party modules require a valid per-module unsandboxed grant or refuse with
  `module.placement.guest-unavailable`, and `force-guest` refuses grants-bearing modules with no
  in-process fallback. `sandbox.grants.json` is a signed capability declaration for guest
  execution, not a module-selected mode or authority grant; `modules.placement`
  (`RL_MODULE_PLACEMENT`) chooses `official-guest` (default), `official-in-process` (fast path) or
  `force-guest` (emergency/strict). Publisher/third-party registry modules are guest-only by
  default, except for the explicit dangerous per-module unsandboxed opt-in
  (`rl module unsandboxed plan|grant|revoke`; typed API `IModulesApi.*ModuleUnsandboxed*`) outside
  `force-guest`; the grant is durable, profile-scoped, double-confirmed (reviewed plan hash +
  explicit consent; API `ConsentGrant` with `Write` + `Execute`), bound to exact module identity,
  invalidated by update/identity change, fail-closed on malformed store, ignored by `force-guest`,
  and has no automatic fallback. Desktop UI wiring is pending. A per-module in-process run has full
  launcher-user rights. Guest HTTP is streamed in bounded chunks with a 2 GiB cumulative cap,
  per-chunk idle timeout, origin/path grants, host-followed redirect validation and cross-origin
  `Authorization`/`Cookie` stripping. Dispatch consent for selected paths, launch, external
  handoff and process sessions is derived host-side from command declarations and parsed values
  (write consent requires `ParamEffect.Write`/`Delete` on `ParamControl.File`/`Directory` inputs;
  matched paths must be fully qualified and exact); guest process sessions run through native helper
  command mode (namespaces, private mount root, Landlock, restricted seccomp with no network and no
  `kill(2)`, cgroups/rlimits) while host `LaunchWorkflow` remains the only approved game launch
  path. Guest account material stays host-side through the session-file projection; import staging
  copies user-selected directories into writable roots; selected-file staging/export uses exact
  per-dispatch consent; Java home inspection is host-proxied; the guest store implements atomic
  semantics; share, server-browser(+join), netplay, attachment and launch-extension contributions,
  package components (`components.json`, DRG `drg-codec`)
  are forwarded;
  request-carried launch `Arguments`, generic `IExternalHandoff`, host-held `usage: http`
  credential header injection (secret-looking declared host setting, optional prefix, per-origin/
  redirect-hop injection, never guest-visible, guest same-name header refused), the host-proxied
  `IAccountLaunchWorkflow` account material seam (manifest-declared capability, placeholder
  injection, only explicitly non-secret visible facts, lease disposed, direct guest broker
  material/token calls refused), and the generic bounded-JSON contract extension-point lane are
  implemented (legacy CLR extension points rejected with `guest.legacy-extension-point`; no
  ContractGen v2 schema validation yet). `usage: launch`/`usage: tool` credential grants remain
  unsupported (no injection path; required ones refused, optional ones skipped). Known residual limits
  are tracked in [known-gaps.md](known-gaps.md): post-dispatch-only storage budget checks,
  restricted process syscall allowlist, unsupported guest contribution families
  (`accountProvider`, `storeIntegration`, `daemonHandler`), large-share payloads
  over the 64 KiB envelope, host share-apply dispatch-consent gap, no legacy SQLite state
  migration, remaining non-migrated registry modules, persistent setup root settings for
  RimWorld/Terraria/Minecraft/Hytale/HoYo/DRG, DRG host-trusted components refused/skipped under `force-guest`, no
  desktop UI for unsandboxed grants, and no background grant/refresh scheduler.
- **Next cuts (remaining work):** keep CI exercising both placements for grants-bearing official
  games; qualify `force-guest` for DRG's host-trusted package component (`drg-codec`) by
  moving native codec/patch payload work behind guest-qualified tool/blob seams; migrate other registry modules with
  `sandbox.grants.json` where qualified;
  implement contribution forwarding for the remaining unsupported guest families; wire the host
  share-apply dispatch consent and blob staging for large share payloads; add ContractGen v2
  generated schema validation for the contract extension-point lane; add in-flight
  storage/cgroup filesystem quota; define legacy in-process SQLite state migration or explicit
  re-import; wire desktop UI for unsandboxed plan/grant/revoke; qualify Windows/macOS; keep
  `--help` optimization deferred to the planned CLI rewrite; evaluate reserved-worker policy only
  if measured idle/latency savings justify it.
- **Update rule:** after each cut, update this section and the Stage table only when its exit
  gate has observed evidence; keep detailed requirements in the linked specification documents.
- **Stop conditions:** any forbidden passive work, sentinel execution, missing security control,
  silent profile fallback, hand-edited baseline/lock, unsupported platform claimed as qualified,
  or budget miss without recorded evidence or revision blocks the cut.
- **Execution gates:** run one repository gate at a time under the workspace build lock; never
  run sibling `dotnet` gates in parallel. Regenerate contract/test baselines through scripts and
  keep all update-approval environment variables unset for the gate run.
