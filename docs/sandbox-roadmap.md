# Module sandbox implementation roadmap

Status: implementation in progress — Linux x86-64 guest runtime, `Re.Sandbox.ModuleWorker`, noun-scoped grants/approvals, host-call bridge/proxies, native-helper command mode and release hardening are implemented; Windows/macOS targets and residual gaps open; see [known-gaps.md](known-gaps.md) · Owner: rook · Read next: [Module isolation](module-sandbox.md), [sandbox protocol](sandbox-protocol.md)

Cross-repository plan bringing the implementation in line with
[module sandbox](module-sandbox.md), [guest protocol](sandbox-protocol.md), [performance
requirements](sandbox-performance.md) and [platform profiles](sandbox-platforms.md). Those docs own
requirements; this page owns ordering, choices, cut boundaries, owners and progress. Current
behavior: [security.md](security.md), [known-gaps.md](known-gaps.md), [app-invariants.md](app-invariants.md).

## Audit baseline

| Surface | Observed baseline |
|---|---|
| Official modules | Bundled release members (`library`, `library.local`, `sharing`, Linux-only `proton`) stay in-process, not grant-eligible. Registry modules (`rook-modules`, `rook-games`, `accounts`) use the signed official-add-on snapshot and host placement policy like third-party modules (`security.md`). |
| Passive CLI | `--version`, `--help`/`-h` root/group/leaf, `module list|show|audit|schema`, `library list|show`, `completion` scripts, `cache status`, default `status` and fresh-snapshot `completion complete` bypass product initialization. Snapshots bind to catalog generation; `status`/library report unknown/stale; explicit `--refresh` is live. Module list/show/audit read catalog-bound inventory (no root scan). Help uses the command-surface snapshot or built-in root help; full 184-command packaged snapshot misses 100 ms p95 (~140 ms) pending CLI rewrite; completion misses fall through. |
| Install/update/rollback/verify | Staged packages pass bounded data-only `ModulePackageInspector` (manifest, trust, revocation, ABI, entry metadata, dependencies, tree); package code never executes during mutation; next startup places by host policy; refused placement never falls back. |
| Isolated execution | `ModuleExecution.Isolated`, `RL_MODULE_WORKER`, self-hosted worker removed at contract 5; manifest `execution: in-process` only. Linux x86-64 guest: `native/rook-sandbox`, `SandboxExecutor.ExecuteChannelAsync`, release-owned `Re.Sandbox.Worker`/`Re.Sandbox.ModuleWorker`, strict framed channel, broker session/ledger, noun-scoped grants/approval, host-call bridge/proxies, command-mode confinement, `tools/Re.SandboxProbe` and qualification harness. Windows/macOS have no qualified guest profile. |
| Discovery/storage | Canonical descriptor codec, file-tree/digest seal, release inventory generator/verifier, atomic catalog-generation store, bounded indexed descriptor pages and generation-bound observations exist with tests. Active startup/daemon reload publish generations when admitted manifests change; completion uses catalog pointer; default status/library/help read host snapshots; active startup publishes command-surface snapshot; catalog-bound module projections wired. Runtime inventory enforcement, per-domain revocation sequencing and shared durable policy epoch remain. |
| Experiments | `tools/Re.SandboxLab` is outside the solution and exercises the compiled fixture under bubblewrap namespaces only; [results](sandbox-lab.md#reference-experiment) are not a qualified platform profile. |
| Reusable seams | Kernel capabilities/journal/content store, `SecretAliasBroker`, `ProcessSupervisor`/content deployment, `LaunchWorkflow`/`ApprovedStarter`, `ProviderRegistry` policy and AOT completion helper exist; need host-owned adapter/broker seams, not guest exposure. |

Production budgets in [sandbox-performance.md](sandbox-performance.md#evidence-before-changing-the-sdk)
remain unmet on some passive commands; they gate Stage 1, not a post-hoc adjustment.

## Proposed fixed choices for Stage 0

Defaults recorded as ADRs/contract constants before dependent code lands; not shipped behavior until then.

| Topic | Choice |
|---|---|
| Contract cut | One breaking cutover in Stage 3: `ModuleContract.Version` 5, schema 5, package format 2, signature v6; no legacy shims or automatic migration of old roots/grants/trust/settings |
| Source of truth | Static canonical JSON descriptors and closed operation schemas generated from build-time declarations; one schema yields C# host/client/handler, WIT bindings and fixtures; release members and guests share generated contract/validation; no second rich in-process API |
| Release authority | Protected release inventory generated into the verified launcher artifact, bound to update-role key/release image, sole exact-match authority for in-process release members; manifest distribution/dir/prefix/publisher signature never grants role. Includes release id, RID, module id/version, descriptor digest, tree, entry, dependencies, runner and policy versions |
| Package policy | External packages guest-only. Data-only asset packages and module-owned data share the bounded inspector/catalog; mixed roles refused. No `kind: library`, generic broker hooks or dynamic runtime contributions |
| Catalog/reads | New store outside legacy `data/user-modules`/install roots holds immutable revisions, catalog snapshots, observations and dependency edges; atomic pointer publication with recovery; readers pin generations; passive requests open only catalog/read-model store, never `product.db`, jobs, vault, `PluginHost` or module loading |
| Read models | Host observations carry origin/scope/generation/age/validation; queries show stale/unknown without starting providers; refresh is explicit; read models/caches never authorize launch/apply |
| Execution | Native supervisor/helper owns Linux controls; minimal release-owned worker bootstrap has no host composition/store/plugin host; fresh worker per invocation; at most one unassigned reserved worker after measured gate; dedicated inherited pipe pair with [framing/bounds](sandbox-protocol.md#channel-and-lifetime) |
| Authority | Host broker resolves effective decision (exports ∩ deployment/runtime/profile ceilings ∩ invocation scope ∩ delegation), issues opaque resource ids and single-use plan-bound tickets, checks labels, maintains policy epoch/operation ledger/cross-profile lock order; per-domain signed revocation metadata enforces sequence/watermark outside guest storage |
| Platform rollout | Linux x86-64 only target for first cutover; passive catalog/reads on all platforms; Windows/macOS external executable modules report `sandbox.unavailable` until qualified (Windows LPAC/AppContainer + Job; macOS Virtualization.framework or reviewed component profile) |
| Contract process | Preserve public SDK through Stages 1–2; Stage 3 uses ADRs, script-regenerated locks/baselines/test baselines and sequential gates; never hand-edit locks or bypass `UPDATE_API_APPROVALS` guards |

## Stage plan and gates

| Stage | Deliverable | Exit gate | Status |
|---|---|---|---|
| 0 | Decisions, schemas, owners, finite model checks | ADRs, owners, canonical schema constants; model checks cover inventory, descriptors, revocation domains, policy epoch, flow labels | done — ADRs 0003–0008, ownership/custody, finite checks, canonical schema ownership landed with contract-5 cut |
| 1 | Passive data-only read path | Sentinel inert through data/list/verify/update; zero forbidden work on passive commands; production/daemon budgets on scale matrix; no guest dependency resolves | in progress — help/library/status/module list/show/audit/completion snapshot paths passive and sentinel-inert; inventory catalog-bound; 100-sample matrix: module-list p95 97.8/93.1/102.4/173.8 ms at 1/11/101/1001; module-show growth +4.3/+8.9 ms; status/completion/version/helper pass; `--help` ~145 ms misses 100 ms; `module audit` 601.6 ms at 1001 |
| 2 | Confined execution prototype (Linux x86-64) | One runner passes qualification; fresh/reserved/broker/composition measured; no fallback when controls/profile unavailable | in progress — helper passes delegated qualification (29 checks), hostile stress (106), managed hostile .NET (137), protocol fuzz (82+68), crash/fencing (60 cases/558 checks); fresh p50 179.9 ms wall/118.4 ms internal; fan-out 2/4/8 p50 175.8/190.2/285.8 ms; seccomp no-exec bootstrap; broker session wires authority/approval/ledger and fences epoch changes; full deterministic channel binding/commands and complete revocation-domain enforcement remain |
| 3 | Contract cutover/tooling | One generated fixture through CLI/daemon/desktop; release-member and guest share validation; upgrade/disable/revocation/recovery/rollback proved; legacy refused | landed for contract 5 — schema IR/validator + deterministic C#, WIT, Dart generators in `tools/Re.ContractGen`; package format 2, signature v6, schema 5, contract 5 cutover with legacy removal, registry enforcement, thin SDK/testing split; schema-1 enrollment + schema-2 per-domain signed revocation + release-inventory authority; shared `ModuleDescriptorCanonical` emitter links generation/signing/verification; no host reflection |
| 4 | Capability-family migration | Each family meets [evidence](module-sandbox.md#implementation-order-and-release-criteria); no direct privileged effects/rich state crosses seam; inventory shrinks | in progress — Sunrise, SS14, HoYo family, RimWorld, Terraria, Minecraft, Hytale, DRG carry signed grants + guest tests and run in guest; bounded HTTP, per-dispatch consent, confined sessions, account projection, import staging, Java inspection, atomic store, launch Arguments, handoff/selected-file/credential/account seams, share/server-browser/netplay/attachment/extension forwarding landed; Host-domain coordinator, policy-epoch/ledger integration and domain-enforced revocation still open |
| 5 | Additional qualified targets | Windows/macOS/component pass qualification separately; support matrix + emergency disable updated | planned |

### Stage 0 — decisions before code

- ADRs for descriptor/package/release inventory; guest authority/coordinator/per-domain revocation; catalog generations/read models; Linux-first narrowing.
- Canonical descriptor/package constants/limits; schema IR and canonical JSON rules in `rook-core`.
- Extend [`sandbox-model.py`](../workspace/sandbox-model.py) with finite checks for inventory exact match, descriptor vocabulary/bounds, revocation sequence/watermark, policy epoch/ledger lock order, labels, plan-bound tickets.
- Record owners/custody: protected inventory under update role; namespace enrollment/publisher keys; shared policy epoch/ledger/locks; revocation domains.
- Reconcile edges: asset packages share inspector; development-profile rules explicit; dynamic feeds become cataloged snapshots; preserve [provider-roadmap.md](../workspace/provider-roadmap.md) and [friction](../workspace/friction/INDEX.md).
- Keep public SDK/manifest/package formats unchanged in Stage 0.

### Stage 1 — Passive data-only read path

- Internal descriptor model/canonical emitter for base modules/fixtures.
- One bounded data-only inspector for manifests/descriptors, archives, PE, trees, dependencies, digests, signatures, revocation, shared by install/update/rollback/verify/check/registry/startup.
- Protected inventory generated/embedded in launcher, bound to update role/release image; replace hardcoded base ids in packaging/gate; only exact matches get release-member role.
- Catalog/read-model store outside legacy roots with immutable revisions, dependency graph, atomic pointer publication/recovery, pinned readers, distinct schema/protocol versions, generation matching; refuse overlapping roots; no copying old grants/trust/settings/profile.
- Split startup: passive commands use minimal reader before product store/jobs/vault/host/workflows/loader; static surface/indexed pages for help/completion/list/status/library.
- Host observations with origin/scope/generation/age/validation + explicit refresh; passive returns stale/unknown; action paths validate freshness.
- Completion snapshot derived from catalog generation; `rl-complete` AOT no-argument path stays minimal.
- Sentinel packages/fixtures, forbidden-work instrumentation, production benchmark matrix 0..1,000 descriptors on one-shot CLI/daemon; if budgets miss, record and revise explicitly.
- External admission/execution remain closed.

### Stage 2 — Confined execution prototype

- Native supervisor/profile seam in `Re.Platform.Local` (helper built/shipped as artifact): namespaces, read-only runtime/package view, minimal env, no inherited descriptors/credentials, capability drop, no-new-privileges, Landlock ABI/rights checks, arch seccomp allowlist, W^X proof or AOT/non-JIT worker, cgroup v2 subtree limits, diagnostics disable/socket absence, cancellation/teardown/reap; typed `sandbox.unavailable`, never silent unconfined.
- Minimal release-owned worker bootstrap and framed channel: handshake, descriptor hash, strict framing/bounds before allocation, one terminal result, cancel/close/reap, no host reflection/store/plugin host; fresh worker per invocation, no pooling.
- Host seam `Inspect`/`Invoke`/`Request`, broker skeleton with channel/principal, policy epoch/ledger/locks, approval tickets/data-flow labels/revocation domains; request/reply caps and duplicate-key rules.
- Prototype real runner/broker operations: constrained sorter, metadata preview, managed .NET worker with real dependency tree, multi-provider fan-out; measure fresh vs reserved, startup, memory, cancellation, broker throughput.
- Qualification suite with canary/denial/escape, W^X, diagnostics socket, file-descriptor leakage, symlink/remap boundary, cgroup, timeout/cancel, crash/fencing; fuzz channel/protocol; verify no fallback on missing controls.
- Keep external admission closed; Windows/macOS executable modules disabled.

### Stage 3 — Contract cutover, SDK and tooling

- Coordinated breaking train: `ModuleContract.Version` 5, schema 5, package format 2, signature v6; contract locks/API/test baselines regenerated; sequential gates; no hand edits.
- Schema-first generator: schema IR → C# descriptors/handlers/clients/dispatchers, WIT/Dart bindings, fixtures and deterministic test broker; one generated contract shared by release members and guests; host validation path; no separate rich API; ContractGen v2 `extensionPoints`.
- Thin `Re.Module.Sdk` authoring package without host impl; keep `Re.Module.Testing` separate; analyzers, rook-devkit templates/skills/onboarding/fixture guidance updated.
- Registry/package tooling format 2: canonical descriptors, index agreement, package/index verification; namespace enrollment, revocation sequence/watermark, registry quality gates.
- Durable launch/approval ledger prepare/freeze/approve/commit; plan-digest checks; shared policy epoch/lock order; data-flow labels; per-domain revocation; sandbox-model checks.
- Documentation reflects guest/thin SDK; prove one fixture through CLI/daemon/desktop plus upgrade/disable/recovery/rollback and legacy refusal; verify release-inventory authority and no host reflection.
- Roll out to `rook-core`, `rook`, `rook-modules`, `rook-games`, `rook-registry`, `rook-devkit`, `apps/desktop`, `libs/ReLib` as needed.

### Stage 4 — Capability-family migration

Migrate providers, recipes, accounts, deployment, external handoff and netplay to descriptors and
host-owned effects per priorities; core stays neutral. Each family meets the evidence list in
[module-isolation release criteria](module-sandbox.md#implementation-order-and-release-criteria),
proves its real journey (offline library, store handoff, managed game through exit), tests
[privileged operations](sandbox-protocol.md#privileged-operations), interruption and revocation, and
has no game branch in shared code or privileged effect crossing the seam. Do not migrate a feature
on an unqualified platform without an explicit narrowed support decision. Release inventory shrinks
as families move. Current status/details: table above and [security.md](security.md).

### Stage 5 — Additional qualified targets

Qualify Windows LPAC/AppContainer with non-breakaway Job Object, handle inheritance rules and ACL
profile; macOS via Virtualization.framework or separately reviewed non-JIT component profile;
evaluate pinned Wasmtime component runner. Each target gets its own profile, qualification report,
unavailable/disable path and support-matrix update; requalify after runtime/kernel/OS/runner/policy
changes. No target ships without measured evidence.

## Repository ownership during implementation

| Repository | Primary deliverables |
|---|---|
| `rook-core` | Contract version/canon, descriptor/schema IR, generated constants, ABI baselines/locks, contract ADRs |
| `rook` | Descriptor/inspector/catalog/read-model modules, protected inventory generation, passive split, host broker/authority/coordinator, `Re.Platform.Local` sandbox/helper, worker bootstrap, `tools/Re.SandboxProbe`, `tools/Re.ContractGen`, SDK/analyzers/testing packages, protocol/codec/dispatcher, gates |
| `rook-modules` | 13 provider/data modules migrated to descriptors/host-owned effects; recipe-pack catalog/tests |
| `rook-games` | 8 game modules / 11 compiled titles: 7 single-game modules + HoYo family module `hoyo` (DRG carries `drg-codec` component; `drg-mint` separate) migrated to descriptors/read models, host-owned effects and tests |
| `rook-registry` | Format 2 indexes/descriptors, namespace enrollment, revocation sequence/watermark, registry gates, signed release |
| `rook-devkit` | Generator use, templates/skills/onboarding, diagnostics, fixture guidance |
| `apps/desktop` | Typed daemon client, generated read models/contracts, passive refresh/age UX, generation/attach updates, stale-view tests |
| `libs/ReLib` | Only if a generated SDK/ABI consumer needs adaptation |

## Working tracker

Open implementation gaps are tracked in [`../workspace/friction/INDEX.md`](../workspace/friction/INDEX.md);
accepted provider decisions in [`../workspace/provider-roadmap.md`](../workspace/provider-roadmap.md).
Stage 1 budgets: [sandbox-performance.md](sandbox-performance.md#evidence-before-changing-the-sdk);
experiments: [sandbox-lab.md](sandbox-lab.md#reference-experiment); model checks:
[`../workspace/sandbox-model.py`](../workspace/sandbox-model.py); ADRs:
[adr/README.md](adr/README.md). This page records milestones, not status claims; green gates and
current limits live in [`security.md`](security.md) and [`known-gaps.md`](known-gaps.md).
