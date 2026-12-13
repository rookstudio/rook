# Extension modules and shared libraries — validated direction

Status: **implemented for the first-party provider seams**. Builder, loader, broker lifecycle and
the first production points are in the tree; the broad library-packaging contract remains cut.
Owner: workspace. Read next: [`README.md`](README.md),
[`../docs/module-sdk.md`](../docs/module-sdk.md),
[`../../rook-games/games/drg/README.md`](../../rook-games/games/drg/README.md).

This is the validated direction plus the implemented slice. It was reviewed against the loader,
host, registry, test hosts and the DRG/DrgMint split (`rook-games@9b6db37`). The reviews changed
the plan: the broad platform contract is **not** the next step; one narrow bug fix and one narrow
broker pilot are.

## Implementation status

| Ring | State | Evidence |
|---|---|---|
| Ring 0 — fix the DRG/DrgMint handoff | **done** | `DrgCrossModuleLoaderTests`, `ModuleTestHostTests` fork tests, `ModsApplyWithAProviderInstallsItsRuntimeFile` |
| Ring 1 — `drg/integration@1` pilot | **done for DRG** | `DrgMintModuleTests`, `TwoProvidersRefuseApplyInsteadOfBuildingAPlainPak`, `DrgProviderSecurityTests` |
| Host point status / optional lookup | **done** | `ExtensionPointStatus`, `IExtensionPoint.Verdicts`, `IActivationContext.TryExtensionPoint`; `Re.Abi` approval + contract lock |
| Ring 2 — `ModuleOrigin`, contribution ids | **done** | see §7; `ModuleOrigin`, `ContributionStatus` provenance and host tests |
| Ring 3 — schema 4 `requires`, signature v4 | **done for the dependency path** | see §8; `requires`, normalized ordering, signature v4, pinned tests |
| Library provider points | **done** | `library/compatibility@1`, `library/metadata@1`, `library/import@1`; owner/provider tests |
| `kind: library`, `provides`, `sharedAssemblies` | **still cut** | no consumer; see §3 and §9 |

## Verdict

- The direction is sound: typed, owned, late-bound extension points are the right cross-module
  mechanism for an ecosystem.
- The broad package contract is **still no-go**: `kind: library`, `provides`, `sharedAssemblies`
  and runtime registry removal have no consumer and would add a fourth dependency representation.
  The three library behavior points now ship because each replaces a real closed switch and is
  consumed by the same module that owns it.
- The concrete "reality" failure was DRG/DrgMint: the provider handoff through `ModuleServices`
  **did not work in production**, and the tests could not see it. The fix and its guard are now in
  the tree (`FR-0122`).
- Correct sequence:
  1. **Ring 0** — fix the DRG/DrgMint handoff with `Export`/`Import`, make the test host
     fork-faithful, add a loader-level cross-module test. No manifest or ABI change. **Done.**
  2. **Ring 1** — migrate the same handoff to one owned extension point; add statuses, conflict
     detection, provider snapshotting and lifecycle. Still no schema bump; the additive ABI members
     are approved. **Done for DRG.**
  3. **Ring 2** — additive host API (`ModuleOrigin`, contribution status), with approval baselines
     only. Keep `ModuleContract.Version` at 3 if the changes are additive. **Done.**
  4. **Ring 3** — schema 4 `requires` and signature v4. **Done for the manifest/dependency path.**
     `provides`, shared-assembly declarations and `kind: library` remain cut until a real consumer
     and a host/registry-owned policy exist.

## 1. What exists, and the split that matters

The code has two composition layers with different semantics:

| Layer | Mechanism | Binding | What it supports | What it cannot do |
|---|---|---|---|---|
| Module registration | `IModuleBuilder`, `ModuleServices` | **Early**: each module gets a forked bag; `AbsorbFrom` updates only the live bag | Host services, one-way base→dependent services | A base module cannot see a provider that registers later; no versions, no verdicts |
| Plugin broker | `IPluginBuilder`, `IActivationContext`, `Export`/`Import`, extension points | **Late**: all `Configure` calls finish before imports/contributions commit | Cross-module imports, typed contributions, point policy, trust, statuses/verdicts, live export/command withdrawal | Registry contributions made during module registration remain restart-scoped; dynamic single-slot contributions are refused |

The distinction is load-bearing. `library.local` owns `library/compatibility@1` and binds its slot
during activation; `proton` contributes `ICompatibilityRuntime` statically. DRG uses the same
principle through `drg/integration@1`: `DrgProductPlugin` declares the point and binds a slot
during activation, while `DrgMint` contributes statically.

Production facts:

- `PlatformVocabularyPlugin` declares the two `re.vocab/*` points; `DrgProductPlugin` declares
  `drg/integration@1`; `LocalLibraryPlugin`, `MetadataLibraryPlugin` and `ImportLibraryPlugin`
  declare `library/compatibility@1`, `library/metadata@1` and `library/import@1`;
- `ProtonCompatibilityPlugin` is the first production provider on a point; the former
  `library.local` → `ICompatibilityRuntime` import is gone;
- metadata and import built-ins are ordinary contributions, so the owner consumes the same point a
  package can extend; there is no second built-in-only switch;
- there is no production publisher/subscriber on `IEvents`;
- `PluginHost.ApplyAsync` has no production caller; `Seed`/`BuildAsync` activates all plugins;
- `WireMode` is enforced: `Serializable` (the default) refuses runtime contributions with a
  `wire-runtime` verdict because they have no wire representation; a point that accepts runtime
  values must declare `InProcessOnly`;
- `OnConflict.AskUser` is wired to `PromptConflictDemand` in the CLI and daemon; a non-interactive
  run still yields no candidate instead of choosing one;
- `ModuleTestHost` uses the real `PluginHost` and now forks services per module; the divergent
  second resolver is the legacy `Re.Testing.TestHost` and the capturing `ModuleConformance` builder.

## 2. DRG / DrgMint: the fixed handoff

The original composition captured a per-module `ModuleServices` fork and resolved
`IDrgIntegrationProvider` lazily. `LauncherModuleLoader` forks per module and absorbs into the live
bag only, so a provider registered by the later `drg-mint` module was permanently invisible. The
fixture masked it by pre-seeding the service and the test host did not fork, so every test composed
a shape production never creates.

The fixed composition:

- `DrgProductPlugin.Configure` declares `drg/integration@1` with
  `Cardinality.One`, `OnConflict.Fail`, `MinimumTrust.Unsigned`, `WireMode.InProcessOnly`;
- `DrgProductPlugin.ActivateAsync` binds a `DrgIntegrationSlot` through
  `IActivationContext.TryExtensionPoint`;
- `DrgMintPlugin.Configure` contributes `IDrgIntegrationProvider` statically;
- `DrgIntegrator` reads the slot's `TryGetSingle`, never a service bag.

A point now exposes `Status` (`Ready`, `Conflicted`, `DeniedByTrust`, `Misconfigured`) and
`Verdicts`, so absence, conflict and denial are distinguishable without parsing a reason string.
Duplicate point declarations fail the later owner; dynamic contributions to a single slot are
refused with a typed verdict.

Provider guards in the same slice:

- an operation takes one `DrgIntegrationSnapshot`; the build digest and marker include provider
  id, version and runtime cache key, so a plain artifact cannot be reused for a provider build;
- `RuntimeFileName` is validated as one safe file name and the cache write is confined;
- provider `Files` paths are normalized to `FSD/` or `Engine/` and rejected on traversal;
- `LaunchArguments` are restricted to the exact `-disablemodding` allowlist;
- runtime ownership is a byte digest comparison, not the contributor's `IsCurrentRuntimeFile`
  predicate;
- a conflict, denied point or throwing provider refuses apply/play with a typed error instead of
  silently building a plain pak.

`drg-mint` remains unsigned; the point's `MinimumTrust` is therefore `Unsigned`, not `Signed`.
`DrgAssetEdit.Apply` is still an `Action<string>` for the first-party pilot; a declarative edit DTO
is required before this becomes a public provider contract.

## 3. Corrected gap list

### P0 — correctness, no new public contract — done

- **Admission cascades.** `Order` still reports missing required manifests; the admission loop
  now also skips a module when a required dependency was refused by trust/ABI/Register or by the
  same-name assembly check. Optional requirements never skip. `MissingAdmissionDependency` is the
  single decision and has a loader test.
- **Same-name assemblies are checked.** `ConflictingAssemblyModules` hashes every non-platform
  DLL over the admitted snapshots before the ALC is created. A later module with different bytes
  for the same file name is rejected with both module ids and its snapshot removed; identical
  bytes still share one ALC copy.
- **Export factories run in the owner container.** `ExportEntry` carries the owner
  `IServiceProvider`; `ResolveStaged` and the live resolver both call the factory with that
  container, never the importer's.

### P1 — broker lifecycle, no schema bump — done where the broker owns the surface

- **Exports and commands leave with the plugin.** `WithdrawRuntimeState` removes the plugin's
  `_exports`; activation re-adds them idempotently. `CommandIds`/`Declarations` return nothing for
  an inactive plugin, and dispatch/completion refuse an inactive source. Component definitions
  remain durable store schema and are never pruned.
- **Structural vs live availability.** Required imports are still resolved over the staged
  exports before activation. After commit, `ResolveService` only accepts an export whose source is
  `Activating` or `Active`, so `IImport.IsAvailable` reflects a live provider.
- **Topological activation.** `ApplyAsync` orders activation by required import edges with
  registration order as the tie-breaker. A cycle fails its nodes with a `re.import` diagnostic
  (`import-cycle`); a missing live provider fails the importer with `import-unavailable`.
- **Runtime disable cascade.** `ApplyAsync` is serialized, so overlapping callers cannot activate
  the same plugin twice. Disabling a provider also disables active importers that lose their only
  required source; re-applying the provider and importer reactivates them. `ApplyAsync` still
  has no production caller. Registry contributions are now generation-owned: the loader tracks
  identity-checked cleanups and account/share handles, so `LauncherModuleSet.Unload` withdraws
  netplay adapters, server browsers, party providers, game cards/providers and account/share
  entries. Disabling one plugin without unloading its generation remains broker-local; unloading
  the module generation is the supported registry lifecycle.
- **Diagnostics.** Ring 2 populates module id, manifest version, broker contribution id and
  stable reason code; `re.import` is the named lifecycle diagnostic. `rl module list --health`
  now surfaces refused point verdicts under the contributing module, including trust, conflict,
  misconfiguration and unknown-point errors. Honored and superseded verdicts stay quiet. The same
  health view lists duplicate decisions from the provider registries.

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

- `LoaderFamilies.All` is the built-in list of BepInEx 5, BepInEx 6 and recursive MelonLoader.
  The descriptors live in the shared `Re.GameFamilies.Loaders` assembly, not in the Recipes
  module, so the runtime and the generator read the same primitive. `LoaderFamilyRegistry`
  provides a keyed compiled-descriptor set for a caller that needs to add a first-party family
  without changing pack data.
- `GamePack` keeps its public `bepinex-thunderstore/v1` / `melonloader-thunderstore/v1`
  constants as aliases of the shared descriptor names and a static `knownPrimitives` set including
  the three loader primitives.
- `Re.Tool.EcosystemSync` references the shared `LoaderFamilies` directly (`Gateway.cs:235-261`,
  `PackBuilder.cs:105`), so the **generator** is closed too.
- FR-0115: 96 of 412 Thunderstore games are catalog-only; classic MelonLoader and other families
  cannot become packs by adding data. The friction entry explicitly says: add compiled
  loader-family primitives with exact allowlists, digests and staged commits; **do not widen the
  pack schema into an install-rule language**.

So an extension point is necessary but not sufficient. The descriptor extraction is the first
step; the remaining compiler-visible provider contract is still cut because no second implementer
with real installation rules exists. The correct shape is a **compiled loader-family primitive
SDK**:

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

## 5. Ring 0 — composition fidelity (done)

The handoff is late-bound. `DrgMintPlugin.Configure` contributes `IDrgIntegrationProvider` to
`drg/integration@1`; `DrgProductPlugin` declares the point and binds a `DrgIntegrationSlot` during
activation; `DrgIntegrator` reads the slot's `TryGetSingle`, never a service bag.

The test host now reproduces production:

- `ModuleTestHost` accepts several modules and registers each against a `ModuleServices` fork,
  absorbing after successful registration like `LauncherModuleLoader`;
- `DrgModuleFixture` composes a second test-provider module instead of pre-seeding the service;
- `DrgCrossModuleLoaderTests` copies the shipping `drg` and `drg-mint` outputs into two module
  directories, runs `LauncherModuleLoader.Load` + `PluginHost.BuildAsync`, and asserts the provider
  reached the DRG slot;
- `ModuleTestHostTests` pins both fork directions, including that an earlier module's captured fork
  is not backfilled.

Acceptance is covered by `ModsApplyWithAProviderInstallsItsRuntimeFile` and
`ModsApplyWithoutProviderBuildsAPlainPak`. The P1 lifecycle work below now also withdraws exports
and command declarations when the plugin leaves the active set.

## 6. Ring 1 — one extension point pilot on DRG (done)

Owner: `DrgProductPlugin`, because `IModuleBuilder` has no `DefineExtensionPoint`. `DrgModule`
creates a `DrgIntegrationSlot`; the owner declares the point in `Configure` and binds it in
`ActivateAsync` via `IActivationContext.TryExtensionPoint`; `DeactivateAsync` unbinds. `DrgMint`
contributes statically from its plugin. The additive ABI members are in the approved `Re.Abi`
surface and `contracts.lock.json`.

Point:

```text
id: drg/integration@1
policy: Cardinality.One, Ordering.Priority, OnConflict.Fail,
        MinimumTrust.Unsigned, WireMode.InProcessOnly
```

`Unsigned` is deliberate: the documented `drg-mint` package is unsigned. If the team requires
`Signed`, the packaging script must fail without a key and the README must say so; tests must use
the same trust mode as production.

Host additions (additive, not a `ModuleContract.Version` bump; implemented):

- `IExtensionPoint<T>.Status` and `Verdicts` so absent ≠ conflicted ≠ denied ≠ misconfigured;
- `IActivationContext.TryExtensionPoint<T>`;
- duplicate point declaration fails the later plugin;
- dynamic contributions to `Cardinality.One` are refused with a `Conflicted` verdict.

`ContributionStatus` metadata (module id, manifest version, broker-assigned contribution id,
reason code) is implemented in Ring 2: the broker now receives `ModuleOrigin` at registration.

DRG-specific correctness (implemented):

- Each public operation takes one `DrgIntegrationSnapshot`; status carries it to launch, so a
  status read and the following launch cannot mix providers.
- A throwing provider yields a `Misconfigured` snapshot/refusal, not a broken read-only status.
- The build digest and marker include provider id + version + runtime cache key.
- Conflict is not absence: two providers produce `drg.provider-conflict` and no plain pak.
- `RuntimeFileName` is confined, provider `Files` are normalized, `LaunchArguments` use the exact
  allowlist, and runtime ownership is a byte digest, not the contributor predicate.
- `DrgAssetEdit.Apply` remains `Action<string>` for the first-party pilot; a declarative DTO is
  required before publishing this as a third-party contract.

State table:

| Provider state | Point | Apply | Play | Status | Files |
|---|---|---|---|---|---|
| Absent | 0 honored | plain pak | no provider checks | "no external provider" | no runtime |
| One ready | 1 honored | patched pak + runtime | args added; runtime required | provider present | managed |
| Two providers, `Fail` | 0 honored, both `Conflicted` | refuse | refuse | warning + verdicts | unchanged |
| Wrong contract | 0 honored, `Misconfigured` | refuse | refuse | update hint | unchanged |
| Denied by trust | 0 honored, `DeniedByTrust` | refuse | refuse | named source/trust | unchanged |
| Disabled | 0 honored | rebuild plain; remove owned runtime | no args; refuse if stale owned pak | warning | reconciled on apply |
| Provider throws | snapshot `Misconfigured` | fail before commit | refuse | warning, no throw | unchanged |
| Owner inactive | point may exist | refuse "owner inactive" | refuse | warning | unchanged |

## 7. Ring 2 — additive host API (baselines, no contract bump) — done

- `ModuleOrigin` on `PluginHost.AddPlugin`: module id, manifest version, schema, generation id,
  snapshot path, verification. Exposed on `IActivationContext` and recorded on the per-module
  `ModuleServices` fork. The loader supplies it from `LoadedModule`; the assembly is never asked
  to declare its own origin.
- `ContributionStatus` now carries `ModuleId`, `ModuleVersion`, a broker-assigned `ContributionId`
  and a stable `ReasonCode`; the host fills them from the registered origin and every refusal path
  uses one helper.
- `LoadedModule.Origin` and `LauncherModuleSet.OriginOf(plugin)` expose the same provenance to
  composition roots; `ModuleTestHost` passes a synthetic test origin.
- `ModuleContract.Version` stays 3. The `Re.Abi` approval and both `contracts.lock.json` records
  were regenerated deliberately.

## 8. Ring 3 — schema 4 `requires` and signature v4 — dependency path done

- `requires: [{ id, range, optional }]` is schema 4. `ModuleManifest.Requirements()` normalizes it
  with legacy `after`/`afterOptional` into one sorted dependency list. The loader's `Order` checks
  an installed version against the range, refuses a required mismatch, and lets an optional mismatch
  order without skipping the dependent. `ModuleTrustAudit`, `ModuleRegistryChecker`, removal checks
  and `SignatureDeclarations` use the same list.
- Signature version 4 appends one `requires` line per normalized dependency after the game lines;
  pinned trust requires v4. A v3 signature is refused because a `requires` range could otherwise be
  changed after signing. The package writer now signs v4.
- `ModuleContract.Version` stays 3. Manifest schema 4 is separate from the assembly contract.
- `provides`, `sharedAssemblies` and `kind: library` remain cut: no consumer and no host/registry
  policy. Do not let a module self-declare shared identity; the host allowlist and file digests
  remain authoritative.
- `library.metadata` and `library.import` now expose ordered points because their built-ins were
  already multiple implementations behind a closed switch. `library.install` remains closed: its
  typed recipe steps are data/effects with one engine, not a provider set, and no second engine
  exists. Do not add a point for it merely to make every module symmetric.

## 8.1 Production seam map after this slice

Every first-party non-game module has one of three states: it owns a typed point, it consumes a
host registry, or it has no multiple-implementation seam and deliberately has no point.

| Module | Seam | State | Guard |
|---|---|---|---|
| `accounts.microsoft`, `accounts.elyby` | `AddAccountProvider` → host `AccountProviderRegistry` | registry sufficient | loader dedupe/apply; account tests |
| `dev` | product commands and static module inspection | no point | schema 1–4 compatibility, audit policy tests |
| `discord` | observer over `IPlayStats` and `PartyInviteRegistry` | no point; observer is deferred | service tests |
| `library` | `IGameStatusRegistry` consumer, one read model | registry sufficient | catalog cache revision test |
| `library.local` | owns `library/compatibility@1`; exports `ILibraryRecipeAuthority` | point owner | `LibraryCompatibilityPointTests` |
| `library.metadata` | owns `library/metadata@1`; built-ins are contributions | point owner + consumer | `LibraryMetadataPointTests` |
| `library.import` | owns `library/import@1`; nine built-ins are contributions | point owner + consumer | `LibraryImportPointTests` |
| `library.install` | typed installer engine over `ILibraryRecipeAuthority` | no point; single engine | install lifecycle and game-conflict tests |
| `netplay` | consumes `NetplayGameRegistry`; contributes party source/joiner live | registries sufficient | `NetplayPartyRegistrationTests` |
| `proton` | contributes `library/compatibility@1` | point provider | `LibraryCompatibilityPointTests` |
| `recipes` | compiled loader-family descriptors; no generic point | no point; generator is outside the broker | `LoaderFamilyTests` |
| `steam` | `IGameStatusProvider` registry; one live catalog source | registry sufficient | `SteamLiveCatalogTests` |
| DRG / DrgMint | owns/contributes `drg/integration@1` | point owner + provider | DRG cross-module tests |

Rules from this map:

- A module that owns a command surface but has one implementation (dev, discord) does not get a
  point. A provider contract needs a second implementer and a consumer, not symmetry.
- Host registries remain the right seam for value contributions (accounts, game cards, netplay,
  party). They already carry key lookup, duplicate handling, ordering and removal.
- A point lives next to the code that consumes it. The contract and id live in `Re.Product`, so a
  provider never references the owner module.


## 8.2 Keyed provider registries and lifecycle

`Re.Product.ProviderRegistry<TKey,TProvider>` is the one keyed set behind the host registries:

- duplicate policy (`Reject`, `FirstWins`, `Replace`) with `ProviderConflict` diagnostics;
- stable priority/declaration order and a monotonic revision/change event;
- `ProviderRegistration` handles that remove exactly their own entry;
- owner-scoped removal and identity-checked removal for stale generations.

Migrated registries: `AccountProviderRegistry`, `ShareGameRegistry`, `NetplayGameRegistry`,
`ServerBrowserRegistry`, `PartyInviteRegistry`, and the internals of `GameStatusRegistry`.
The legacy `Register`/`Add`/`AddSource`/`AddJoiner` methods remain void for source and binary
compatibility; `RegisterWithOwner`, `AddWithOwner`, `AddSourceWithOwner` and `AddJoinerWithOwner`
return the handles the composition tracks.

`LauncherModuleSet.Track` runs cleanups in reverse order when a generation unloads. The loader
tracks netplay/server/party additions and game-status additions by reference; the composition
tracks account/share handles after the load succeeds. A stale handle or an old generation cannot
remove a replacement provider with the same id.

## 9. Cut list

- `kind: library`.
- `provides` and `sharedAssemblies` as manifest fields.
- `ContributionMeta.ContractVersion`, `Policy.Owner`, `Policy.Stability`, and a point change
  signal with no consumer.
- Generic gate/observer/decorator APIs; keep the table as design guidance only.
- Runtime hot-reload/disable UI; restart is honest until registry removal and cascade exist.
- `Re.Module.Library.Runtime` split and `Re.GameFamilies.*` packaging.
- Any `ModuleContract.Version` bump without a breaking change that requires it.

## 10. Stop/go gates

**Ring 0 gate: met.** `DrgCrossModuleLoaderTests` composes the shipping modules through the real
loader; `ModsApplyWithAProviderInstallsItsRuntimeFile` and `ModsApplyWithoutProviderBuildsAPlainPak`
cover both outputs; `ModuleTestHostTests` proves the per-module fork.

**Ring 1 gate: met for DRG.** `BrokerTests` covers duplicate-point, conflict, status and dynamic
single-slot refusal; `TwoProvidersRefuseApplyInsteadOfBuildingAPlainPak` proves no plain-pak
fallback; `DrgProviderSecurityTests` covers the runtime/pak/launch guards.

**Ring 3 dependency gate: met.** `requires` is parsed, normalized, order-checked and bound by
signature v4; pinned tests refuse v3 and a changed range. **Stop `kind: library`, `provides` and
`sharedAssemblies`** until a real second consumer exists and a host/registry-owned policy plus
approval/lock migration is scheduled as one coordinated change.

## 11. Open decisions

1. **Resolved:** the point pilot shipped first because it is the durable seam; the service fork is
   no longer used for the provider.
2. **Resolved for the pilot:** `drg-mint` is unsigned and the point's minimum is `Unsigned`. Sign
   before any public registry release.
3. **Open:** keep `Action<string>` for the trusted first-party provider, or replace it with a
   declarative edit DTO before publishing the contract? Recommendation: declarative for anything
   published.
4. **Resolved:** schema 4 `requires` and signature v4 are implemented; the narrower dependency
   path does not need `kind: library` or `provides`.
5. **Open, deferred:** NuGet contract pack or loader-owned shared allowlist? Recommendation:
   loader-owned allowlist plus signed file digests; no manifest self-declaration.
6. **Resolved:** stay at `ModuleContract.Version` 3; only a breaking positional contract change
   justifies 4.

## Evidence index

- Loader/order: `rook/src/Re.Modules/LauncherModuleLoader.cs:434-950`, `:1269-1360`,
  `:1428-1571`.
- Host lifecycle/exports: `rook/src/Re.Host/PluginHost.cs:278-340`, `:533-749`.
- Extension contract: `rook-core/src/Re.Abi/ExtensionPoints.cs`,
  `rook-core/src/Re.Abi/Lifecycle.cs`, `rook-core/src/Re.Abi/Trust.cs`.
- Module contract: `rook/src/Re.Module.Contracts/ModuleContracts.cs:150-303`.
- Registries: `rook/src/Re.Cli.App/Program.cs:258-299`.
- DRG/DrgMint: `rook-games/games/drg/src/Re.Eco.Drg/DrgIntegrationPoint.cs`,
  `DrgIntegrationProvider.cs`, `DrgIntegrator.cs`, `Re.Module.Drg/DrgIntegrationSlot.cs`,
  `Re.Module.Drg/DrgProductPlugin.cs`, `Re.Module.DrgMint/DrgMintPlugin.cs`, both `module.json` files.
- Guards: `rook-games/games/drg/tests/Re.Module.Drg.Tests/DrgCrossModuleLoaderTests.cs`,
  `DrgModuleHostTests.cs`, `rook-games/games/drg/tests/Re.Eco.Drg.Tests/DrgProviderSecurityTests.cs`,
  `rook/tests/Re.Module.Testing.Tests/ModuleTestHostTests.cs`,
  `rook/tests/Re.Host.Tests/BrokerTests.cs`.
- Prior research: `research/nexus-vortex/*`, `research/launcher-landscape-2026-12.md`.
