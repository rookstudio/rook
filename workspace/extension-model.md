# Extension modules and shared libraries — validated direction

Status: **draft after six independent reviews; not committed**. Owner: workspace. Read next:
[`README.md`](README.md), [`../docs/module-sdk.md`](../docs/module-sdk.md),
[`../../rook-games/games/drg/README.md`](../../rook-games/games/drg/README.md).

This is a research/design record, not implemented behavior. It was reviewed against the current
loader, host, registry, test hosts and the DRG/DrgMint split (`rook-games@9b6db37`). The reviews
changed the plan: the broad platform contract is **not** the next step; one narrow bug fix and one
narrow broker pilot are.

## Verdict

- The direction is sound: typed, owned, late-bound extension points are the right cross-module
  mechanism for an ecosystem.
- The broad roadmap is **no-go now**: schema 4, `kind: library`, `provides`, `sharedAssemblies`,
  a `ModuleContract.Version` bump and runtime disable are premature. They have no consumer, add a
  fourth dependency representation, and would ship before the existing broker is sound.
- The concrete "reality" failure is DRG/DrgMint: the provider handoff through `ModuleServices`
  **does not work in production**, and the tests cannot see it.
- Correct sequence:
  1. **Ring 0** — fix the DRG/DrgMint handoff with `Export`/`Import`, make the test host
     fork-faithful, add a loader-level cross-module test. No manifest or ABI change.
  2. **Ring 1** — migrate the same handoff to one owned extension point; add statuses, conflict
     detection, provider snapshotting and lifecycle. Still no schema or ABI bump.
  3. **Ring 2** — additive host API (`ModuleOrigin`, `TryExtensionPoint`, contribution status), with
     approval baselines only. Keep `ModuleContract.Version` at 3 if the changes are additive.
  4. **Ring 3** — schema 4 `requires` and signature v4, only after a real consumer and the stop/go
     gates below. Defer `provides`, shared-assembly declarations and `kind: library`.

## 1. What exists, and the split that matters

The code has two composition layers with different semantics:

| Layer | Mechanism | Binding | What it supports | What it cannot do |
|---|---|---|---|---|
| Module registration | `IModuleBuilder`, `ModuleServices` | **Early**: each module gets a forked bag; `AbsorbFrom` updates only the live bag | Host services, one-way base→dependent services | A base module cannot see a provider that registers later; no versions, no verdicts |
| Plugin broker | `IPluginBuilder`, `IActivationContext`, `Export`/`Import`, extension points | **Late**: all `Configure` calls finish before imports/contributions commit | Cross-module imports, typed contributions, point policy, trust, verdicts | No lifecycle-aware exports yet; no versioned points; dynamic contributions bypass policy |

The distinction is load-bearing. `library.local` imports `ICompatibilityRuntime` from `proton`
optional (`LocalLibraryPlugin.cs:19`) and that works because `Import` is late-bound. `drg` looks up
`IDrgIntegrationProvider` from a captured service bag (`DrgModule.cs:71`) and that cannot work when
`drg-mint` registers later.

Production facts:

- only `PlatformVocabularyPlugin` declares extension points; `re.games/definitions` is defined but
  never declared;
- the only production `Import` is `library.local` ← `ICompatibilityRuntime` ← `proton`;
- there is no production publisher/subscriber on `IEvents`;
- `PluginHost.ApplyAsync` has no production caller; `Seed`/`BuildAsync` activates all plugins;
- `WireMode` is never read;
- `OnConflict.AskUser` has no production `IConflictDemand`, so it degrades to `Fail`;
- `ModuleTestHost` uses the real `PluginHost`; the divergent second resolver is the legacy
  `Re.Testing.TestHost` and the capturing `ModuleConformance` builder.

## 2. DRG / DrgMint reality check

DRG exposes `IDrgIntegrationProvider` in `Re.Eco.Drg` (`DrgIntegrationProvider.cs`). The official
module builds a `DrgIntegrator` with `() => services.Find<IDrgIntegrationProvider>()`
(`DrgModule.cs:71`). DrgMint is a separate module (`afterOptional: ["drg"]`) that calls
`builder.Services.Provide<IDrgIntegrationProvider>(new DrgMintProvider())`
(`DrgMintModule.cs:22`).

### The handoff is broken in production

`LauncherModuleLoader` forks `ModuleServices` per module (`LauncherModuleLoader.cs:619`).
`DrgModule` captures its fork. `DrgMint` later provides into a different fork; `AbsorbFrom` updates
the live bag only (`:933`). The captured fork never sees the provider. The lazy `Func` makes the
failure look deliberate; it always returns null.

The tests pass because `DrgModuleFixture` seeds the provider before starting the module
(`DrgModuleFixture.cs:104-105`), and `ModuleTestHost` passes one live bag to one module rather than
forking per module. That is the exact composition production does not create.

Consequence: installing `drg-mint` today produces no Mint patches, no Mint assets, no runtime DLL
and no launch arguments. The README claims otherwise.

### The provider contract itself needs guards before it goes live

- `DrgAssetEdit.Apply` is `Action<string>` invoked inside the build (`DrgIntegrationProvider.cs`,
  `DrgIntegrator.cs:502`). It is code execution inside the game's effect path, not a data record.
- `RuntimeFileName` is joined into a cache path without confinement (`DrgIntegrator.cs:95-121`);
  a provider can supply `../` or an absolute path. `DrgConfinement` protects other paths but not
  this one.
- Provider `Files` are written as raw pak paths (`:518-521`), unlike mod entries, which go through
  `DrgPak.Normalize`.
- `LaunchArguments` are appended without an allowlist or exact consent (`DrgLaunch.cs:107-108`).
- `IsCurrentRuntimeFile` lets the contributor decide whether an existing DLL is "ours"; ownership
  must come from the owner marker/digest, not a contributor predicate.
- Provider getters are called from status/launch/build without a single snapshot; a throwing or
  non-deterministic provider can break a read-only status or make preview ≠ apply.
- The build digest and marker ignore provider identity (`DrgIntegrator.cs:592-610`). Enabling Mint
  after a plain build can reuse the plain pak while writing the DLL; disabling it can leave the DLL
  and launch without the provider arguments.
- `drg-mint` is packaged unsigned unless `RL_MODULE_SIGNING_KEY` is set; its manifest is
  `distribution: registry` but it is not in the child registry. A point with
  `MinimumTrust: Signed` would deny it in production, while `ModuleTestHost` defaults to `Signed`
  and hides the mismatch.

## 3. Corrected gap list

### P0 — correctness, no new public contract

- **Early-bound service bag.** A later provider is invisible to an earlier module. Fix the real
  handoff with `Export`/`Import` (or a scoped late view); do not call this a point yet.
- **Admission does not cascade.** `Order` runs before trust/ABI/Register
  (`LauncherModuleLoader.cs:434`, admission `:451-950`). Skip a module only when a transitive
  **required** `after` edge is refused; never skip an `afterOptional` dependent. Cover `Register`
  failures, not only manifest-stage failures.
- **Same-name assemblies first-load silently.** `_loadedModules[name]` (`:1458-1471`) has no
  version/digest check. This is the real risk for the DRG contract copy. Check it after admission
  and before the ALC is created, over the admitted directories, and name both module ids.
- **Dynamic contributions bypass policy.** `Contribute` checks existence/type/liveness/trust but
  appends directly; it cannot apply cardinality/order/conflict, which are async. Either restrict
  dynamic contributions to `Many` points or define a synchronous refusal/queue rule.
- **Duplicate point declarations are silent.** First declaration wins with no verdict
  (`:455-470`). Fail the later plugin with a named diagnostic. Do not add a self-declared `Owner`
  field; derive ownership from loader-supplied module origin.
- **Export factory gets the importer's container.** `entry.Factory(container)` (`:738-749`) is a
  latent public-ABI bug; fix it, but it is not today's failure path because production factories
  are `_ => ...`.
- **Test-host divergence.** `ModuleTestHost` uses the real broker; the legacy `Re.Testing.TestHost`
  uses singleton exports and a different resolver. Do not build a lifecycle test on the legacy
  host.

### P1 — broker lifecycle, no schema bump

- **Exports/commands survive disable/failure.** `WithdrawRuntimeState` prunes only subscriptions
  and dynamic entries (`:593-605`); `_exports` is never pruned and `CommandDispatcher` does not
  check `PluginState`. Do **not** prune component definitions: they are durable store schema
  (`ComponentStore.cs:110-115`).
- **Export availability has two meanings.** Required imports are resolved before any plugin is
  active (`:387-410`). Keep structural availability (`Resolved` provider) for the resolve fixpoint
  and add live availability (`Active`) for runtime `IImport`. Land it with topological activation,
  not before.
- **Activation order.** `ApplyAsync` activates in registration order (`:101-116`). Sort by required
  import edges (Kahn, min-heap on registration index), fail SCCs with a named `re.import`
  diagnostic, keep registration order for ties.
- **Runtime disable.** `ApplyAsync` has no production caller and is not safe as-is: overlapping
  reconciliations can re-enter `ActivatePluginAsync`; disabling a provider does not cascade to
  importers; registry contributions (accounts, share, games, netplay, browsers, party, dynamic
  commands) cannot be removed. Treat disable as restart-scoped until those are fixed.
- **Diagnostics.** `ContributionStatus` has point/source/verdict/reason only (`Trust.cs:40-41`);
  no production surface reads it. Add module id, manifest version, broker-assigned contribution id
  and stable reason code; redact exception text; include signer/digest evidence in the detail.

### P2 — library/packaging, deferred

- `kind: library` is a new closed enum value in a manifest that rejects unknown members; it forces
  updates in `ModuleKinds`, registry kind validation, checker kind equality, audit, list grouping,
  schema, devkit and templates. It buys only surface filtering; dependency resolution already keys
  on `requires`.
- `provides` has no consumer: `requires` references module ids, registry dependencies are
  `(Id, Range)`, and the loader never reads contract names.
- `sharedAssemblies` duplicates the host-owned `ModuleAssemblySharing` allowlist and the signed
  `files` digests; a self-declared shared identity is a supply-chain decision, not a module claim.
- `Re.Module.Library.Runtime` is not a contract assembly; its public surface is concrete helpers.
  The real contracts `ILibraryRecipeAuthority` and `ICompatibilityRuntime` live in `Re.Product`.
  Split it only when a second consumer exists.
- `Re.GameFamilies.*` is referenced only by `Re.Module.Recipes`; there is no cross-package
  divergence today.

## 4. Target model, scoped

Two layers, not one:

- **Verbs** remain the platform's cross-ecosystem contract (ADR-0005): `SubjectKindDeclaration`,
  `Aspects`, `SubjectRouter`. A third-party provider binds to a verb and serves any ecosystem that
  claims it.
- **Extension points** are an **intra-ecosystem** typed composition contract: an owner module
  declares a point and a contract, extensions contribute. `drg/integration` is deliberately
  DRG-only; it is not a replacement for a verb and must not be described as one.

Hook classes, in order of risk:

| Class | Purpose | Rule |
|---|---|---|
| Contribution | Static data/declarations | Ordered, owned, diagnosed |
| Provider | Typed service by contract | Owner resolves; optional absence is clean; effect-bearing providers need guards |
| Gate | Veto/amend before an effect | Returns a typed decision/proposal; owner revalidates; no side effects |
| Observer | Post-fact notification | After commit, out of the effect path, redacted, lifetime-bound |
| Decorator | Pure result enrichment | Additive-only, deterministic, owner applies the fold |

Do not build a generic interceptor, Harmony/Mono.Cecil patching, or a second mutable service
locator. The contribution graph must stay attributable.

## Platform-wide provider map

DRG is one visible consumer, not the whole problem. The platform has three different kinds of
seam, and only one of them is missing:

| Kind | Examples | Today | What is missing | Verdict |
|---|---|---|---|---|
| Value contribution | game cards, subject kinds, sources, account/share/netplay/server/party providers | registries + two `re.vocab` points | common lifecycle/version/diagnostics; some registries are invisible to the loader | Standardize, do not replace |
| Behavior provider | recipes loader families, library metadata/import/install, Proton compatibility, DRG integration | hardcoded switches, one `Export`, service bag | typed contract, keyed registry, ordering/eligibility, versions, conflict/absence, lifecycle | This is the real gap |
| Policy/observer | launch gates, content plan gates, diagnostics, presence | host-owned workflows, unused `IEvents` | no public seam; high abuse potential | Add only with an owner and consent |

The platform should not grow one generic hook API. It should grow **two reusable provider shapes**:

1. **Single-slot provider** — `Cardinality.One`, explicit conflict, used by DRG integration and
   compatibility runtimes.
2. **Keyed provider chain** — lookup by key (`game id`, `loader primitive`, `provider id`), ordered,
   with eligibility (platform/game version/contract version) and verdicts. This is what recipes
   loader families, metadata providers, import scanners, netplay, server browsers and game cards
   actually are.

The five bespoke registries (`AccountProviderRegistry`, `ShareGameRegistry`,
`NetplayGameRegistry`, `ServerBrowserRegistry`, `PartyInviteRegistry`, and the dynamic command/
game-status providers) should converge on the same keyed-provider contract or at least the same
rules: first/priority winner, duplicate verdict, eligibility, remove/disable, diagnostics. Adding a
new `IExtensionPoint<T>` for each would create a sixth convention.

### Recipes: loader families are compiled primitives, not pack fields

Recipes is the best platform-wide example after DRG:

- `LoaderFamilies.All` is a closed list of BepInEx 5, BepInEx 6 and recursive MelonLoader
  (`LoaderFamilies.cs:63-64`).
- `GamePack` has closed constants `bepinex-thunderstore/v1` / `melonloader-thunderstore/v1`
  (`GamePack.cs:14-15`) and a static `knownPrimitives` set including the three loader primitives.
- `Re.Tool.EcosystemSync` references `LoaderFamilies` directly (`Gateway.cs:235-261`,
  `PackBuilder.cs:105`), so the **generator** is closed too.
- FR-0115: 96 of 412 Thunderstore games are catalog-only; classic MelonLoader and other families
  cannot become packs by adding data. The friction entry explicitly says: add compiled
  loader-family primitives with exact allowlists, digests and staged commits; **do not widen the
  pack schema into an install-rule language**.

So an extension point is necessary but not sufficient. The correct shape is a **compiled
loader-family primitive SDK**:

- a public `LoaderFamilyProvider` contract (primitive id, family, profile primitive/variant, label,
  preloader, base roots, log paths, config roots, archive mapper, install/allowlist rules);
- a registry keyed by primitive/family, owned by Recipes;
- `GamePack.Validate` and `requires.primitives` consult installed providers, not a static set;
- the pack admission/index records the provider id, contract version and primitive;
- `Re.Tool.EcosystemSync` reads provider descriptors so generated packs and catalog reasons stay
  truthful;
- `LoaderInstaller`/`LoaderArchive` remain generic; the provider supplies family-specific mapping
  and rules;
- the pack schema stays data-only: no scripts, paths or install-rule language.

The first implementation should be first-party (classic MelonLoader, then a named family such as
Northstar/Shimloader) and should ship exact allowlists, digests and staged commits. Only after that
does a third-party provider point make sense. Opening the runtime point without the generator and
pack descriptor path would create another `re.games/definitions`: declared, never contributed.

### Other platform candidates, ranked

| Candidate | Second implementer exists? | Shape | When |
|---|---|---|---|
| DRG integration | yes (`drg-mint`); currently broken | single-slot | Ring 0/1 now |
| Recipes loader families | yes (classic MelonLoader, other families; FR-0115) | keyed provider + generator descriptor | after broker lifecycle; medium/large |
| Library metadata providers | yes (steam/igdb/steamgriddb already switch) | keyed/ordered chain | after Ring 1; small contract |
| Library import scanners | yes (8 scanners in one array) | keyed/ordered chain | after Ring 1; medium |
| Proton compatibility | yes (one provider; possible third-party runtimes) | single-slot owned by the consumer (`library.local`) | with broker lifecycle |
| Content catalog providers | no shared contract; each game implements `IContentGame` | per-game provider chain, not global | defer |
| Account/share/netplay/server/party | already registries | standardize on keyed provider rules | lifecycle work |
| Launch/content gates, observers | no owner yet | gate/observer per owner | defer; no generic API |
| Library runtime packaging | no external consumer | contract pack + host allowlist | defer |

The key platform conclusion: **recipes does not need “an EP” in the abstract; it needs a compiled
primitive SDK plus a generator that can see it.** Metadata/import need a much smaller keyed provider
chain. DRG needs a single-slot point and lifecycle. Treating all three as one `IExtensionPoint<T>`
would hide the real cost and produce dead points.

## 5. Ring 0 — fix the DRG/DrgMint handoff (no contract change)

Use the existing broker, not a new point:

- `DrgMintModule.Register` adds a plugin; its `Configure` calls
  `builder.Export<IDrgIntegrationProvider>(_ => new DrgMintProvider())`.
- `DrgProductPlugin.Configure` calls
  `builder.Import<IDrgIntegrationProvider>(ImportPolicy.Optional)` and binds the import to a
  `DrgIntegrationSlot` shared with `DrgIntegrator`.
- `DrgIntegrator` reads the slot's `TryGet`; remove the `services.Find` closure.
- Cache the first successful provider so every resolve does not reconstruct it.
- Keep `afterOptional: ["drg"]` for assembly ordering; imports resolve regardless of module order.

Make the test host reproduce production:

- `ModuleTestHost` must accept multiple modules and register each against a fork of `ModuleServices`,
  then absorb into the live bag, matching `LauncherModuleLoader`.
- Remove the pre-seeded provider from `DrgModuleFixture`; add a test provider module/plugin.
- Add a loader-level `DrgCrossModuleLoaderTests` that copies `drg`, `drg-mint` and the shared
  contract into two module directories, runs `LauncherModuleLoader.Load` + `PluginHost.BuildAsync`,
  and asserts the provider is honored and apply uses it.

Acceptance: with both modules installed through a production-faithful composition, `rl drg mods
apply --allow-write` writes the Mint asset edits and `x3daudio1_7.dll`; without `drg-mint`, no
runtime file and a plain pak. This is a bug fix, not a lifecycle claim; exports still survive
disable until Ring 1 is complete.

## 6. Ring 1 — one extension point pilot on DRG (no schema/ABI change)

Owner: a DRG plugin (`DrgProductPlugin` or a dedicated `DrgIntegrationPlugin`), because
`IModuleBuilder` has no `DefineExtensionPoint`. `DrgModule.Register` creates a `DrgIntegrationSlot`;
the owner plugin declares the point in `Configure` and binds it in `ActivateAsync` via a new
`IActivationContext.TryExtensionPoint`; `DeactivateAsync` unbinds. DrgMint contributes statically
from its plugin.

Point:

```text
id: drg/integration@1
policy: Cardinality.One, Ordering.Priority, OnConflict.Fail,
        MinimumTrust.Unsigned, WireMode.InProcessOnly
```

`Unsigned` is deliberate: the documented `drg-mint` package is unsigned. If the team requires
`Signed`, the packaging script must fail without a key and the README must say so; tests must use
the same trust mode as production.

Required host additions (additive, not a `ModuleContract.Version` bump):

- `IExtensionPoint<T>.Statuses` (or a result type) so absent ≠ conflicted ≠ denied ≠ misconfigured;
- `IActivationContext.TryExtensionPoint<T>`;
- `ContributionStatus` gains module id, manifest version, broker-assigned contribution id, reason
  code;
- duplicate point declaration fails the later plugin;
- dynamic contributions to `Cardinality.One` are refused or queued, never silently appended.

DRG-specific correctness:

- Each public operation takes one `DrgIntegrationSnapshot` (availability, provider, source,
  contract version, cache key, reason) and passes it down. Do not re-read the provider mid-operation.
- Provider getters are wrapped: a throwing provider yields `Failed`, not a broken `status`/`play`.
- The build digest and marker include provider id + contract version + a provider cache key.
  Enabling/disabling Mint rebuilds the artifact; disabling removes the provider-owned runtime file.
- Conflict is not absence: two providers must produce a typed `drg.provider-conflict` refusal (or an
  explicit `--without-provider`), not a silent plain pak.
- Security guards before enabling: confine `RuntimeFileName`, normalize provider `Files`, allowlist
  or consent `LaunchArguments`, own `IsCurrentRuntimeFile` from the owner marker/digest, and prefer
  a declarative edit DTO over `Action<string>`.
- Read provider once per operation; the current code reads it repeatedly in apply/status/launch.

State table:

| Provider state | Point | Apply | Play | Status | Files |
|---|---|---|---|---|---|
| Absent | 0 honored | plain pak | no provider checks | "no external provider" | no runtime |
| One ready | 1 honored | patched pak + runtime | args added; runtime required | provider present | managed |
| Two providers, `Fail` | 0 honored, both `Conflicted` | refuse | refuse | warning + verdicts | unchanged |
| Wrong contract | 0 honored, `Misconfigured` | refuse | refuse | update hint | unchanged |
| Denied by trust | 0 honored, `DeniedByTrust` | refuse | refuse | named source/trust | unchanged |
| Disabled | 0 honored | rebuild plain; remove owned runtime | no args; refuse if stale owned pak | warning | reconciled on apply |
| Provider throws | snapshot `Failed` | fail before commit | refuse | warning, no throw | unchanged |
| Owner inactive | point may exist | refuse "owner inactive" | refuse | warning | unchanged |

## 7. Ring 2 — additive host API (baselines, no contract bump)

- `ModuleOrigin` on `PluginHost.AddPlugin`: module id, manifest version, schema, generation id,
  snapshot path, verification. Expose it on `IActivationContext`; record it in `ModuleServices`.
- `ModuleOrigin` fixes diagnostics, point ownership and generation-stale services. The loader
  already has the data (`LoadedModule`); do not derive it from the plugin assembly.
- Add `TryExtensionPoint`, point metadata/status, and contribution ids. Keep `ModuleContract.Version`
  at 3: adding members to `IActivationContext`/`IPluginBuilder` is a source-compatible additive
  change for consumers, but interface implementers must be updated; use init properties or
  secondary constructors, never new positional record parameters.
- Regenerate the approval baselines and `contracts.lock.json` deliberately; do not hand-edit.

## 8. Ring 3 — schema 4 `requires` and signature v4 (deferred)

Only after Ring 0/1 pass and a real second consumer exists.

- Add `requires: [{ id, range, optional }]`, normalized with `after`/`afterOptional` into one
  dependency list used by `Order`, `ModuleTrustAudit`, `ModuleRegistryChecker` and
  `SignatureDeclarations`.
- Add signature version 4 covering `requires`; otherwise a signed manifest can be altered to change
  the dependency graph. Pinned trust requires v4.
- Keep `ModuleContract.Version` at 3. Manifest schema 4 is separate from the assembly contract.
- Do not add `provides`, `sharedAssemblies` or `kind: library` without a consumer and a
  host/registry-owned policy. If shared identity is needed, use the host allowlist plus a digest
  check over admitted directories; do not let a module self-declare it.
- Do not convert `library.metadata`/`library.import`/`library.install` internals into public
  points until each has a real second implementer; the interfaces do not exist and
  `known-gaps.md` says the contracts are absent.

## 9. Cut list

- `kind: library`.
- `provides` and `sharedAssemblies` as manifest fields.
- `ContributionMeta.ContractVersion`, `Policy.Owner`, `Policy.Stability`, `WireMode` (dead), and a
  point change signal with no consumer.
- Generic gate/observer/decorator APIs; keep the table as design guidance only.
- Runtime hot-reload/disable UI; restart is honest until registry removal and cascade exist.
- `Re.Module.Library.Runtime` split and `Re.GameFamilies.*` packaging.
- Any `ModuleContract.Version` bump without a breaking change that requires it.

## 10. Stop/go gates

**Go Ring 0** when a production-faithful two-module composition resolves the provider and apply
uses it; without the provider the output is unchanged; the test host forks like the loader.

**Go Ring 1** when duplicate-point, conflict, status, trust and provider-snapshot tests pass; the
DRG provider security guards are in place; no silent plain-pak fallback on conflict.

**Stop schema 4 / kind / shared declarations** until: the export/command lifecycle is sound; a
real second consumer exists; the SDK is published; signature v4 exists; and the approval/lock
migration is scheduled as one coordinated change.

## 11. Open decisions

1. `Export`/`Import` first, or point first? Recommendation: export/import fixes a user-visible bug
   with no new API; point pilot immediately after.
2. `drg-mint` unsigned with an `Unsigned` point, or sign the package and require `Signed`?
   Recommendation: unsigned for the first-party pilot; sign before any public registry release.
3. Provider contract: keep `Action<string>` (trusted code) or replace with a declarative edit DTO?
   Recommendation: declarative for anything published; `Action<string>` only for the local pilot.
4. `requires` schema 4 now or after a second consumer? Recommendation: after.
5. Shared-library packaging: NuGet contract pack or loader-owned shared allowlist? Recommendation:
   loader-owned allowlist plus signed file digests; no manifest self-declaration.
6. `ModuleContract.Version` 3 or 4? Recommendation: stay at 3; only a breaking positional contract
   change justifies 4.

## Evidence index

- Loader/order: `rook/src/Re.Modules/LauncherModuleLoader.cs:434-950`, `:1269-1360`,
  `:1428-1571`.
- Host lifecycle/exports: `rook/src/Re.Host/PluginHost.cs:278-340`, `:533-749`.
- Extension contract: `rook-core/src/Re.Abi/ExtensionPoints.cs`,
  `rook-core/src/Re.Abi/Lifecycle.cs`, `rook-core/src/Re.Abi/Trust.cs`.
- Module contract: `rook/src/Re.Module.Contracts/ModuleContracts.cs:150-303`.
- Registries: `rook/src/Re.Cli.App/Program.cs:258-299`.
- DRG/DrgMint: `rook-games/games/drg/src/Re.Eco.Drg/DrgIntegrationProvider.cs`,
  `DrgIntegrator.cs`, `Re.Module.Drg/DrgModule.cs:71`,
  `Re.Module.DrgMint/DrgMintModule.cs:22`, both `module.json` files.
- Prior research: `research/nexus-vortex/*`, `research/launcher-landscape-2026-12.md`.
