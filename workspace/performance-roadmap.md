# Performance roadmap and findings

Status: active working register · Owner: rook · Read next: [performance.md](../docs/performance.md)

This is the working TODO roadmap for measured performance findings in the launcher, its modules,
the daemon, and the supporting stores. It is not user-facing specification: measured behavior
stays in [performance.md](../docs/performance.md), proposed scale budgets stay in
[sandbox-performance.md](../docs/sandbox-performance.md), and durable failure modes belong in the
[friction register](friction/README.md).

Entries are temporary working state. When a fix lands, move the item to Done and name the commit,
benchmark or guard that closes it. Keep the detailed entry until the guard exists.

## How to use this register

- IDs are `PR-NNNN` and never reused or renumbered. Append new findings at the end.
- **Problem confidence** and **solution confidence** are separate fields. A real measured problem
  does not imply that the first proposed fix is safe or complete.
  - Problem confidence `high`: reproduced with measurements and the code path is identified.
    `medium`: observed once, or the aggregate cost is measured but the internal split is inferred.
    `low`: suspicion without a measurement.
  - Solution confidence `high`: local change with a clear expected effect and a low-risk guard.
    `medium`: needs design, profiling or a packaging/trust change. `low`: architectural bet that
    needs an ADR before implementation.
- Every open entry names its evidence and next step. Measurements include the artifact, profile
  shape, host conditions and whether the cache was warm.
- Prefer closing one measured hot path before adding speculative work. The TODO order below is the
  current recommendation, not a contract.

## TODO roadmap

### P0 — remove repeated work from every process

- [ ] **PR-0002** Stop double-hashing the entry assembly and parallelise warm module admission.
- [ ] **PR-0003** Make the recipes pack catalog index-first and materialise packs lazily.
- [ ] **PR-0004** Serve passive `module list/show` from the published catalog generation and remove
      the full Respect/`PluginHost` stack from the passive path.
- [ ] **PR-0005** Make the persisted status/overview read model the default; keep live probes behind
      explicit refresh and invalidate on mutation.
- [ ] **PR-0009** Extend startup timing through per-module registration, command execution and
      status providers so future changes are measured at the right boundary.

### P1 — structural reuse and write-path cost

- [ ] **PR-0001** Remove duplicated shared dependencies from module payloads (shared signed
      dependency closure/content-addressed store) and measure admission and RSS.
- [ ] **PR-0006** Avoid synchronous snapshot serialisation/writes on every live `status`; publish on
      change or explicit refresh with a source-generated JSON context.
- [ ] **PR-0007** Reduce `PluginHost` composition and command-catalog cost with lazy plugin
      activation and generated descriptors; remove per-invocation reflection in adapters.

### P2 — investigate after the above

- [ ] **PR-0008** Split module load/JIT cost from registration work and decide whether a signed
      first-party ReadyToRun/composite set or generated static startup data is justified.

### Done

- None yet.

## Measurement snapshot (2026-12-16)

Linux x64, workspace artifact `artifacts/rl-publish/rl` (built 2026-12-16 18:24), a copied profile
with 19 modules (172.4 MiB module bytes), warm persistent snapshot cache, `RL_TRACE_TIMING=1` and
`hyperfine`. The host was shared/noisy, so wall times are directional; duplicate-byte counts and
phase order are deterministic. The workspace artifact predates the latest passive-`status` source
work, so passive `status` is not in this snapshot.

| Path | Observation |
|---|---:|
| `rl --version` | ~41 ms |
| active `rl status` total | ~700–730 ms |
| `paths -> store/jobs -> settings` | ~31–39 ms |
| manifest scan (19 modules) | ~22–25 ms |
| `loader: admission` (warm cache hits) | ~100–130 ms |
| `loader: load/register` (19 modules) | ~165–175 ms |
| `host built` | ~45–50 ms |
| `catalog` | ~18–25 ms |
| live `status`/`overview` work after catalog | ~230–255 ms |
| passive `cache status` / `completion bash` | ~156 / ~159 ms |
| passive `module list` | ~226 ms |
| passive `module show drg` | mean ~479 ms (range 324–643 ms on the noisy host) |

Module subset isolation (warm cache, same binary):

- 4 base modules: `load/register` ~18 ms, admission ~4–5 ms.
- 4 base + `loaders` + `thunderstore` + `recipes`: `load/register` ~111–114 ms, admission ~23–25 ms.

Module payload composition across the copied user modules and the bundled modules: 198 files,
172.4 MiB total, 120 unique file contents, 47.2 MiB unique bytes. **125.3 MiB (73%) is duplicate
content**, including 16 copies of `BouncyCastle.Cryptography.dll` (78.7 MiB total) and 16 copies of
`SharpCompress.dll` (38.1 MiB total).

## Findings

### PR-0001 — Shared module dependencies are duplicated in every module payload

- **Status:** open
- **Priority:** P1
- **Area:** module/packaging
- **Problem confidence:** high
- **Solution confidence:** medium
- **Found:** 2026-12-16
- **Evidence:** payload inventory in the 2026-12-16 snapshot; `rook/workspace/performance-roadmap.md`
  Measurement snapshot above.

**Symptom / hot path.** A 19-module profile carries 172.4 MiB, but only 47.2 MiB is unique content.
Every process fingerprints, verifies and maps the duplicated copies, and the snapshot cache stores
them per module.

**Cause.** Each module package carries its own dependency closure, including the same
`BouncyCastle`, `SharpCompress`, `Re.GameKit` and other assemblies. The trust model currently
requires each signed module directory to own its bytes; hard-linked files are explicitly refused
by `ModuleTrustAudit`/`VerifySignedFiles`, so deduplication cannot be a packaging trick alone.

**Proposal.** Introduce one signed shared dependency closure or content-addressed dependency store:
verify each unique dependency digest once, have module manifests reference the dependency layer,
and load the shared bytes through a controlled load context. Keep the existing per-module manifest
and release inventory binding. As a non-security-changing interim step, parallelise verification and
remove duplicate hashing (PR-0002).

**Confidence notes.** Problem is measured. Solution needs an ADR because it changes package
composition, trust evidence and release provenance; it is not safe to introduce by hard-linking
module files.

**Next step.** Write a small ADR/prototype that computes the unique-dependency graph and measures
admission, snapshot cache size and RSS on the same profile before changing packaging.

### PR-0002 — Warm module admission re-verifies and re-hashes the whole payload, and entry hashes twice

- **Status:** open
- **Priority:** P0
- **Area:** launcher/module-admission
- **Problem confidence:** high
- **Solution confidence:** high for the double-hash and parallelism; medium for deeper caching
- **Found:** 2026-12-16
- **Evidence:** warm `loader: admission` 99–131 ms in the snapshot; `LauncherModuleLoader.cs`
  cache-hit path calls `VerifyManifest` on the snapshot; `VerifySignedFiles` calls `ComputeSha256`
  for every listed file; `ModuleAbi.InspectDependencies` opens every managed DLL; passive
  `ModuleTrustAudit.Inspect` calls `VerifyManifest` and then `ComputeSha256(assemblyPath)` again at
  `ModuleTrustAudit.cs:245`.

**Symptom / hot path.** Warm cache hits still spend ~100–130 ms before a module is loaded. The
same work is repeated sequentially for 19 modules.

**Cause.** `VerifyManifest` verifies every signed file every process by design. The entry assembly
digest produced inside `VerifySignedFiles` is not returned, so `ModuleTrustAudit` hashes the entry
again. `ModuleFingerprint` walks every module tree and `InspectDependencies` opens every managed
DLL in each module; admission has no bounded parallel stage.

**Proposal.** Return the already-computed entry digest from `VerifyManifest` and reuse it in
`ModuleTrustAudit`; remove the second `ComputeSha256`. Run independent per-module admission work
(fingerprint, trust, ABI and dependency inspection) with bounded parallelism while preserving
deterministic error ordering and fail-closed behaviour. Do not skip the snapshot verification
boundary without an explicit trust decision.

**Confidence notes.** Double hashing and sequential work are directly visible in code and phase
timings. Parallelism should reduce wall time, but exact scaling needs a measurement on a quiet host;
security reviewers should confirm that only independent pure checks run concurrently.

**Next step.** Add per-module admission timing, fix the double entry hash, parallelise per-module
checks and compare p50/p95 admission and duplicate error behaviour on the same profile.

### PR-0003 — Recipes pack catalog parses and validates all embedded packs during every registration

- **Status:** open
- **Priority:** P0
- **Area:** module/recipes
- **Problem confidence:** high for the measured `load/register` delta; medium for the exact
  attribution until per-module timing is added
- **Solution confidence:** high for index-first/lazy loading; medium for generated descriptors
- **Found:** 2026-12-16
- **Evidence:** 4 base modules vs base + `loaders` + `thunderstore` + `recipes` adds ~94 ms to
  `load/register` in the snapshot; `RecipesModule.Register` calls `PackCatalog.LoadEmbedded`;
  `PackCatalog` reads 2.4 MiB of embedded JSON and deserialises, validates and hashes every pack in
  `Parallel.For`; `rook/docs/performance.md` records ~80 ms cold for the pack catalog.

**Symptom / hot path.** A platform command that loads the recipes module pays the full pack catalog
cost even when the command only needs the command list, a single pack, or no recipe packs at all.

**Cause.** `PackCatalog.LoadEmbedded` materialises every `GamePack`, runs full `pack.Validate` and
computes a digest for every pack at registration time. `RecipeGameStatusProvider` then iterates all
registrations and probes local content.

**Proposal.** At registration load only the signed index and lightweight registration metadata
(identity, storage key, store identity, display name). Materialise and fully validate a `GamePack`
lazily when a recipe command or a local-content card actually needs it. Keep the signed index and
pack digest verification as the admission boundary for effectful operations. Longer term, generate
compact descriptors for embedded packs at build time instead of parsing JSON at startup.

**Confidence notes.** The subset measurement establishes the hot phase; per-module `Register` timing
is still missing, so the exact split between `RecipesModule.Register`, module JIT and the other two
modules is not proven. The lazy split must preserve diagnostics and validation for malformed packs.

**Next step.** Instrument `module.Register(builder)` per module, then move index parsing and pack
body materialisation behind a lazy accessor and measure startup on the full 19-module profile.

### PR-0004 — Passive CLI commands still compose the full host and audit every module

- **Status:** open
- **Priority:** P0
- **Area:** launcher/cli-passive
- **Problem confidence:** high
- **Solution confidence:** high for catalog-backed `module list/show`; medium for a minimal AOT
  reader/split entry point
- **Found:** 2026-12-16
- **Evidence:** passive `cache status` ~156 ms, `completion bash` ~159 ms, `module list` ~226 ms,
  `module show drg` ~324–643 ms versus `--version` ~41 ms (2026-12-16 snapshot before the passive
  collapse); `PassiveHost` in `src/Re.LauncherHost/PassiveHost.cs` now serves every passive route
  from host-owned read models without a `PluginHost` or `ReCliApplication`; the former
  `ModuleCatalogReadModel` (`ModuleCatalogReadModels.cs`) was deleted as dead weight on 2026-12-16,
  so `module list/show` read `ModuleInventoryReadModel`/`ModuleCatalogStore`; `status` and
  `library` read their own snapshots through `StaticReadModelStore`/`PassiveLibraryRead`.

**Symptom / hot path.** Commands advertised as passive still pay R2R process startup plus
Respect/`PluginHost`/`ReCliApplication` JIT and, for module commands, a full trust audit of every
module tree. `module show drg` audits all modules before filtering to one.

**Cause.** The passive cut narrowed the services but did not remove the generic CLI stack or the
module-audit read. The published `ModuleCatalogStore`/`ModuleCatalogReadModel` is not yet the
source for `module list/show`.

**Proposal.** Serve `module list` and `module show` from the published catalog generation/read
model; reserve `ModuleTrustAudit` for `module audit` and package verification. Move version,
schema, cache status, completion script and passive status/read-model commands onto a minimal
reader that does not construct `PluginHost` or `ReCliApplication`. Evaluate a NativeAOT reader
helper (the existing `rl-complete` pattern) or an AOT launcher wrapper that handles passive
commands and delegates active commands to the full R2R `rl`.

**Confidence notes.** Catalog-backed list/show is a direct replacement with existing tests.
Removing the generic CLI stack from passive commands is a larger packaging/architecture change and
needs an explicit entry-point decision.

**Next step.** Wire `ModuleCatalogReadModel` into passive `module list/show`, add a passive
command benchmark to the workspace evidence, then prototype the minimal reader boundary.

### PR-0005 — Live `status`/`overview` probes run on every one-shot process and rescan providers

- **Status:** open
- **Priority:** P0
- **Area:** launcher/status-read-model
- **Problem confidence:** high for the aggregate cost; medium for the provider split
- **Solution confidence:** high for read-model default; medium for active refresh batching
- **Found:** 2026-12-16
- **Evidence:** ~230–255 ms after `catalog` in the snapshot; `GameStatusProjection.InspectAsync`
  inspects every game; `RecipeGameStatusProvider.ListAsync` loops every pack registration and calls
  `HasLocalContent` (`Directory.Exists` plus `FindStoreApp`); `RecipeRuntime.StoreDiscoveryLifetime`
  is 3 seconds and `SteamEnvironment` caches for 4 seconds, both only inside one process;
  `PlatformStatusPlugin`/`OverviewProductPlugin` both project live status.

**Symptom / hot path.** `rl status`, `rl overview` and daemon/UI reads repeat store discovery,
filesystem probes and per-game inspection on every new process. With many packs and games, the
cost grows with the catalog even when the user only wants the current cards.

**Cause.** Status is a live projection over every provider. Read models exist but are not the
default for the active path, and provider-local short TTL caches do not survive process exit.

**Proposal.** Make the persisted status/overview read model the default for passive reads; show
age/stale/unknown explicitly. Run live providers only on explicit refresh, after mutations, or in a
long-lived daemon generation that can reuse store discovery. In the active refresh path, build one
local-installed/store-app map per store kind and filter registrations against it instead of probing
every pack independently.

**Confidence notes.** The aggregate phase is measured. The exact split across recipe, Steam,
library and compiled-game providers needs per-provider timing; the read-model default is already
being implemented and should be verified before optimising the refresh path.

**Next step.** Finish wiring the read model for `status`/`overview`, measure passive versus
`--refresh`, and add per-provider timing before changing provider internals.

### PR-0006 — Live status publishing serialises and writes a snapshot on every read

- **Status:** open
- **Priority:** P1
- **Area:** launcher/status-read-model
- **Problem confidence:** medium
- **Solution confidence:** high
- **Found:** 2026-12-16
- **Evidence:** `PlatformStatusReadModelPublisher.Publish` constructs a snapshot and calls
  `_store.WritePlatformStatus`; `StaticReadModelStore.WritePlatformStatus` validates the model,
  calls `JsonSerializer.SerializeToUtf8Bytes` and `AtomicFile.Write`; `PlatformStatusReadCapture`
  publishes after every live status read.

**Symptom / hot path.** Active `status` now pays validation, JSON serialisation and an atomic file
write even when the observations did not change. This is a new cost on the active path that was not
isolated in the 2026-12-16 timing snapshot.

**Cause.** Publishing is unconditional and synchronous inside the read.

**Proposal.** Compare a content digest/generation against the last published snapshot and skip
unchanged writes; publish on explicit refresh or asynchronously after the live result is produced,
never failing the command when the write fails. Use a source-generated `JsonSerializerContext` for
the snapshot model and keep the atomic rename contract.

**Confidence notes.** Code path is clear; the absolute cost needs an A/B measurement of active
status with publishing disabled. The fix must not weaken freshness/validation metadata.

**Next step.** Measure publish cost, add content-digest suppression and source-generated JSON, and
assert that passive readers still see the last valid snapshot after a failed/async write.

### PR-0007 — Host composition and catalog construction add fixed per-process overhead

- **Status:** open
- **Priority:** P1
- **Area:** launcher/host-catalog
- **Problem confidence:** high
- **Solution confidence:** medium
- **Found:** 2026-12-16
- **Evidence:** `host built` ~45–50 ms and `catalog` ~18–25 ms in the snapshot; `PluginHost`
  `EnsureResolvedAsync` configures every plugin into a builder, creates a container, resolves
  imports and commits contributions; `ReCliApplication` builds descriptors and Respect routes;
  `RespectAdapter.PluginHandler.BuildInput` and `CommandDispatcher.DispatchObjectAsync` use
  reflection per invocation.

**Symptom / hot path.** Even after module loading is fast, every process pays fixed composition and
catalog work for ~45 plugins and ~250 commands. The active command path also performs reflection
for input construction and handler dispatch.

**Cause.** Runtime registration and reflection remain the default even for first-party modules
whose descriptors and handlers are known at build time.

**Proposal.** Measure per-plugin `Configure` and commit cost, then make non-selected plugins
activation-lazy while keeping declaration discovery. Cache compiled delegates for input binding and
handler dispatch at registration. Longer term, emit static descriptors/handlers per ADR 0003 so
first-party commands do not require runtime reflection or full plugin activation.

**Confidence notes.** Fixed overhead is measured but smaller than module admission and Recipes;
generated descriptors are a multi-repository contract change and should follow P0 work.

**Next step.** Add per-plugin timing, then implement reflection caching as a low-risk first step
and evaluate lazy activation on a representative command root.

### PR-0008 — Module load/JIT cost is not separated from registration work

- **Status:** open
- **Priority:** P2
- **Area:** module/loading
- **Problem confidence:** medium
- **Solution confidence:** low to medium
- **Found:** 2026-12-16
- **Evidence:** 19 modules spend ~165–175 ms in `load/register`; the 4-module base subset spends
  ~18 ms; `rook/docs/performance.md` records ReadyToRun for official modules as rejected because
  isolated module A/B is confounded by mixed dependency bytes and provenance; the current release
  profile is R2R single-file host plus IL modules.

**Symptom / hot path.** Active startup loads 19 collectible-context module assemblies and JITs
their registration and startup paths every process. The current trace cannot tell how much of
`load/register` is JIT, assembly resolution, or module code.

**Cause.** Modules are IL and load into per-generation contexts; the host is ReadyToRun, but module
assemblies are not. Per-module R2R was deferred for provenance and isolation reasons.

**Proposal.** First split load, JIT and `Register` timing. If JIT dominates, design a signed
first-party composite R2R or generated static-startup set whose provenance is bound as one release
inventory; keep third-party modules on the existing IL path. Do not enable per-module R2R
independently.

**Confidence notes.** The aggregate cost is measured; the JIT share is not. The solution touches
release provenance and the module contract, so confidence is intentionally low until measured.

**Next step.** Add per-module timing and runtime JIT diagnostics, then decide whether this path is
worth an ADR.

### PR-0009 — Startup tracing ends at catalog construction and hides per-module/provider costs

- **Status:** open
- **Priority:** P0
- **Area:** launcher/observability
- **Problem confidence:** high
- **Solution confidence:** high
- **Found:** 2026-12-16
- **Evidence:** `StartupTrace.Mark` has marks for `paths`, `store/jobs`, `settings`, `pre-load`,
  module loader phases, `host built` and `catalog`; no marks cover per-module `Register`, command
  execution, status providers or teardown. The `rl status` total is ~700–730 ms while the last
  trace mark is at ~424–496 ms.

**Symptom / hot path.** Performance work cannot attribute the remaining ~230–255 ms of `status`,
the ~94 ms recipes delta, or the passive command floor to a specific module/provider without
guessing.

**Cause.** `StartupTrace` was added for the early startup spine and was not extended to the new
hot paths.

**Proposal.** Add opt-in, allocation-light trace marks around `module.Register(builder)`, each
status provider's `InspectAsync`, catalog execution, and process teardown. Keep the `RL_TRACE_TIMING`
contract and make marks no-ops when disabled. Use the same marks in workspace benchmark evidence.

**Confidence notes.** This is a low-risk instrumentation change with immediate value for every
entry below it.

**Next step.** Add per-module and per-provider marks, then record a fresh 19-module profile before
changing P0 implementations.
