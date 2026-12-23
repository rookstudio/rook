# Extension modules and shared libraries — validated direction

Status: **implemented for the first-party provider seams**; builder, loader, broker lifecycle and first production points are in-tree; broad library-packaging contract remains cut · Owner: workspace · Read next: [`README.md`](README.md), [`../docs/module-sdk.md`](../docs/module-sdk.md), [`provider-roadmap.md`](provider-roadmap.md), [`../../rook-games/games/drg/README.md`](../../rook-games/games/drg/README.md)

This records the validated direction and implemented slice. The broad platform contract is **not**
the next step; the concrete failure was DRG/DrgMint's provider handoff, and the narrow fix + pilot
are in the tree.

## Implementation status

| Ring | State | Evidence |
|---|---|---|
| Ring 0 — DRG/DrgMint handoff | **done** | `DrgCrossModuleLoaderTests`, `ModuleTestHostTests` fork tests, `ModsApplyWithAProviderInstallsItsRuntimeFile` |
| Ring 1 — `drg/integration@1` pilot | **done for DRG** | `DrgMintModuleTests`, `TwoProvidersRefuseApplyInsteadOfBuildingAPlainPak`, `DrgProviderSecurityTests` |
| Host point status/optional lookup | **done** | `ExtensionPointStatus`, `IExtensionPoint.Verdicts`, `IActivationContext.TryExtensionPoint`; `Re.Abi` approval + lock |
| Ring 2 — `ModuleOrigin`, contribution ids | **done** | provenance/contribution status and host tests |
| Ring 3 — schema 4 `requires`, signature v4 | **done for dependency path** | `requires`, normalized ordering, signature v4, pinned tests |
| Library provider points | **done** | `library/compatibility@1`, `library/metadata@1`, `library/import@1`; owner/provider tests |
| `kind: library`, `provides`, `sharedAssemblies` | **still cut** | no consumer; §9 |

## Verdict

- Typed, owned, late-bound extension points are the right cross-module mechanism.
- The broad package contract is **no-go**: `kind: library`, `provides`, `sharedAssemblies` and
  runtime registry removal have no consumer and add a fourth dependency representation. The three
  library behavior points ship because each replaces a real closed switch and is consumed by its
  owning module.
- DRG/DrgMint provider handoff through `ModuleServices` failed in production because the test host
  did not fork; tests now use the real forked `ModuleTestHost` (`FR-0122`).
- Correct sequence (done): Ring 0 fix handoff with `Export`/`Import` and fork-faithful test host;
  Ring 1 migrate to one owned extension point with statuses/conflict/lifecycle (DRG); Ring 2
  additive host API (`ModuleOrigin`, contribution ids); Ring 3 schema 4 `requires` + signature v4.
  `provides`, shared-assembly declarations and `kind: library` remain cut until a real consumer and
  host/registry-owned policy exist.

## What exists, and the split

| Layer | Mechanism | Binding | Supports | Cannot do |
|---|---|---|---|---|
| Module registration | `IModuleBuilder`, `ModuleServices` | **Early**: per-module forked bag; `AbsorbFrom` updates only live bag | Host services, one-way base→dependent | Base cannot see a later provider; no versions/verdicts |
| Plugin broker | `IPluginBuilder`, `IActivationContext`, `Export`/`Import`, extension points, attachments | **Late**: all `Configure` finish before imports/contributions commit | Cross-module imports, typed contributions, policy, trust, statuses/verdicts, withdrawal, suspend/resume | Registry contribution no plugin attaches stays generation-owned; dynamic single-slot refused |

`library.local` owns `library/compatibility@1` and binds its slot during activation; `proton`
contributes statically. DRG uses the same principle through `drg/integration@1`:
`DrgProductPlugin` declares the point/binds a slot; `DrgMint` contributes statically.

Production facts: `PlatformVocabularyPlugin` declares the two `re.vocab/*` points;
`DrgProductPlugin` declares `drg/integration@1`; `LocalLibraryPlugin`, `MetadataLibraryPlugin`,
`ImportLibraryPlugin` declare `library/compatibility@1`, `library/metadata@1`, `library/import@1`;
`ProtonCompatibilityPlugin` is the first production provider; metadata/import built-ins are ordinary
contributions (no second built-in switch); no production publisher/subscriber on `IEvents`;
`PluginHost.ApplyAsync` has no production caller; `WireMode` is enforced (`Serializable` refuses
runtime contributions with `wire-runtime`; runtime values require `InProcessOnly`);
`OnConflict.AskUser` is wired to CLI/daemon prompt, non-interactive yields no candidate;
`ModuleTestHost` uses real `PluginHost` and forks services per module; the legacy
`Re.Testing.TestHost` and capturing `ModuleConformance` builder are separate.

## DRG/DrgMint: fixed handoff

The old composition captured a per-module `ModuleServices` fork and resolved lazily;
`LauncherModuleLoader` absorbs only into the live bag, so a later provider was invisible; the
fixture masked it. Fixed composition: `DrgProductPlugin.Configure` declares
`drg/integration@1` (`Cardinality.One`, `OnConflict.Fail`, `MinimumTrust.Unsigned`,
`WireMode.InProcessOnly`); `ActivateAsync` binds a `DrgIntegrationSlot` via
`TryExtensionPoint`; `DrgMintPlugin.Configure` contributes `IDrgIntegrationProvider` statically;
`DrgIntegrator` reads the slot's `TryGetSingle`, never a service bag.

A point exposes `Status` (`Ready`, `Conflicted`, `DeniedByTrust`, `Misconfigured`). One
`DrgIntegrationSnapshot` flows to operations; build digest/marker include provider id/version/cache
key; `RuntimeFileName` is validated as one safe name and cache writes confined; provider `Files`
normalize to `FSD/`/`Engine/` and reject traversal; `LaunchArguments` restricted to exact
`-disablemodding` allowlist; runtime ownership is byte digest comparison, not contributor promise.
Conflict/denial/throwing provider refuses apply/play with typed errors instead of falling back.

## Corrected gap list

- **P0 (done, no new public contract):** admission cascades; same-name assembly bytes checked (`ConflictingAssemblyModules` hashes non-platform assemblies); export factories run in the owner container.
- **P1 (done where broker owns surface):** exports/commands leave with the plugin (`WithdrawRuntimeState`); structural vs live availability (required imports resolved over staged graph, live status distinct); topological activation (`ApplyAsync` ordered by required imports, serialized so overlapping callers cannot activate early); diagnostics carry module id/manifest version/contribution id/status/errors.
- **P2 (deferred):** `kind: library` new closed enum forces manifest/schema/registry changes; `provides` has no consumer; `sharedAssemblies` duplicates host-owned `ModuleAssemblySharing` allowlist and signed descriptor/file binding; `Re.Module.Library.Runtime` is concrete helpers not a contract; `Re.GameFamilies.*` only referenced by `Re.Module.Recipes` with no cross-package consumer.

## Target model

- **Verbs** remain the cross-ecosystem contract (ADR-0005): subject kinds, commands, operations.
- **Extension points** are an intra-ecosystem typed composition contract owned by a module.
- Contribution classes: Contribution (static declarations, ordered/owned/diagnosed); Provider
  (typed service by contract, optional absence clean, effect-bearing needs guards); Gate
  (veto/amend before effect, typed decision, owner revalidates, no side effects); Observer
  (post-commit notification off effect path, redacted, lifetime-bound); Decorator (pure additive
  enrichment, deterministic, owner applies fold).

## Platform-wide provider map

| Kind | Examples | Today | Missing | Verdict |
|---|---|---|---|---|
| Value contribution | game cards, subject kinds, sources, account/share/netplay/server/party providers | registries + two `re.vocab` points | common lifecycle/version/diagnostics; some registries invisible to loader | Standardize, do not replace |
| Behavior provider | recipes loaders/sources, library metadata/import/install, Proton compatibility, DRG integration | typed points/keyed registries; recipes provider-driven | shared ordering/eligibility/conflict for remaining families | Standardize where a second implementer exists; no generic hook |
| Policy/observer | launch gates, content gates, diagnostics, presence | host workflows; `IEvents` unused | no public seam; abuse potential | Add only with owner and consent |

Recipes: `LoaderFamily`/`ILoaderFamilyProvider` and `IPackageSourceProvider`/`IPackageSource` are
compiled providers; `RecipesModule` resolves both registries from `ModuleServices` and builds
`PackVocabulary`; `Re.Tool.EcosystemSync` constructs first-party providers explicitly; first-party
providers are ordinary modules (`loaders`, `thunderstore`). No `IExtensionPoint<T>` for these yet
(no generator-visible provider). Other candidates: DRG integration (done), recipes loaders (done,
FR-0135), library metadata/import chains (after Ring 1, keyed/ordered), Proton compatibility
(single-slot owned by consumer), content catalog providers (per-game, defer), account/share/
netplay/server/party (keyed registry lifecycle), launch/content gates/observers (defer, no owner),
library runtime packaging (defer, no external consumer).

## Ring summaries

- **Ring 0 (done):** `ModuleTestHost` accepts several modules with per-module `ModuleServices`
  forks; `DrgModuleFixture` composes a second provider module; `DrgCrossModuleLoaderTests` copies
  shipping `drg`/`drg-mint` into two module roots; fork-direction tests include earlier module's
  captured fork not seeing later provider.
- **Ring 1 (done DRG):** `IExtensionPoint<T>.Status`/`Verdicts` distinguish absent/conflicted/
  denied/misconfigured; `IActivationContext.TryExtensionPoint<T>`; duplicate point declaration
  fails later plugin; dynamic contribution to `Cardinality.One` refused `Conflicted`. Provider
  states: absent → plain pak/no checks; one ready → patched pak + runtime; two/Fail → refuse;
  wrong contract/denied/throws → typed refusal/status; disabled → rebuild plain/remove owned
  runtime; owner inactive → refuse/status. `DrgAssetEdit.Apply` remains `Action<string>`
  first-party pilot; declarative DTO not required yet.
- **Ring 2 (done):** `ModuleOrigin` on `AddPlugin` (module id, manifest version, schema,
  generation), `ContributionStatus` carries module id/version/broker contribution id, loaded
  module origin exposed; contract version stayed 3 (additive approvals/locks).
- **Ring 3 (dependency path done):** `requires: [{id, range, optional}]` schema 4; normalized
  ordering; signature v4 appends per normalized dependency; `provides`/`sharedAssemblies`/
  `kind: library` cut; `library.metadata`/`import` own ordered points with built-ins as
  contributions (contract version stayed 3).

## Production seam map

| Module | Seam | State |
|---|---|---|
| `accounts.microsoft`, `accounts.elyby` | `AddAccountProvider` → `AccountProviderRegistry` | registry sufficient; loader dedupe/apply |
| `dev` | product commands/static inspection | no point |
| `discord` | observer over `IPlayStats`/`PartyInviteRegistry` | no point; observer deferred |
| `library` | `IGameStatusRegistry` consumer, one read model | registry sufficient |
| `library.local` | owns `library/compatibility@1`; exports `ILibraryRecipeAuthority` | point owner |
| `library.metadata` | owns `library/metadata@1`; built-ins contributions | point owner + consumer |
| `library.import` | owns `library/import@1`; built-ins contributions | point owner + consumer |
| `library.install` | typed installer engine over authority | no point |
| `netplay` | consumes `NetplayGameRegistry`; party source/joiner | registries sufficient |
| `proton` | contributes `library/compatibility@1` | point provider |
| `recipes` | resolves `LoaderFamilyRegistry`/`PackageSourceRegistry`; providers publish | provider modules + keyed registries; no broker point |
| `steam` | `IGameStatusProvider` registry; live catalog source | registry sufficient |
| DRG / DrgMint | owns/contributes `drg/integration@1` | point owner + provider |

A module with one implementation (dev, discord) gets no point. Host registries remain right for
value contributions; a point lives next to the consuming code, with contract/id in `Re.Product` so
consumers do not depend on the provider implementation.

### Keyed provider registries and lifecycle

`ProviderRegistry<TKey,TProvider>` supports duplicate policy (`Reject`, `FirstWins`, `Replace`) with
`ProviderConflict` diagnostics, stable priority/declaration order, monotonic revision/change event,
`ProviderRegistration` handles removing only their entry, owner-scoped/identity-checked removal for
stale generations, and provider snapshotting/withdrawal for live lifecycle.

## Cut list

- `kind: library`; `provides` and `sharedAssemblies` manifest fields.
- `ContributionMeta.ContractVersion`, `Policy.Owner`, `Policy.Stability` and point change history.
- Generic gate/observer/decorator APIs (table is design guidance only).
- Runtime hot-reload/disable UI; restart is honest until registry removal/cascade exist.
- `Re.Module.Library.Runtime` split and `Re.GameFamilies.*` packaging.
- Any `ModuleContract.Version` bump without a breaking change requiring it.

## Gates and open decisions

- Ring 0 gate met (`DrgCrossModuleLoaderTests` via real loader/fixture; no pre-seeded bag).
- Ring 1 gate met for DRG (`BrokerTests` duplicate/conflict/status/dynamic; provider-security and apply/play refusal tests).
- Ring 3 dependency gate met (`requires` parsed/normalized/order-checked/bound; legacy schema refused).
- Open: whether `library.metadata`/`import` need point ids beyond keyed registries; cache/refresh
  policy for provider observations; third-party provider lifecycle/withdrawal in the UI; whether
  account/share/netplay need a shared keyed-registry base; whether to invest in a generic schema
  generator now (seeded by ContractGen) before a second implementer exists.

## Evidence index

Loader/order: `rook/src/Re.Modules/LauncherModuleLoader.cs`; host lifecycle/exports:
`rook/src/Re.Host/PluginHost.cs`; extension contract: `rook-core/src/Re.Abi/ExtensionPoints.cs`;
module contract: `rook/src/Re.Module.Contracts/ModuleContracts.cs`; registries:
`rook/src/Re.LauncherHost/LauncherHost.cs`; DRG/DrgMint:
`rook-games/games/drg/src/Re.Eco.Drg/DrgIntegrationPoint.cs`; guards:
`rook-games/games/drg/tests/Re.Module.Drg.Tests/DrgCrossModuleLoaderTests.cs`; provider
tests: `ProviderContractTests`; prior research: `research/nexus-vortex/*`,
`research/launcher-landscape-2026-12.md`.
