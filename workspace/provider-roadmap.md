# Provider roadmap — recipes and plugin ownership

Status: **active roadmap**. The first provider slice is implemented; release proof and the public
pack contract are not. Owner: workspace. Read next:
[`extension-model.md`](extension-model.md), [`../docs/module-sdk.md`](../docs/module-sdk.md),
[`../../rook-modules/README.md`](../../rook-modules/README.md).

This is the continuation point for the 2026-12-14 provider slice. It records what is real, what is
still a boundary, and the next acceptance criteria. Do not treat a green source gate as proof that
the official registry can install the new providers.

## Current state

| Repository | Slice commit | State |
|---|---|---|
| `rook-core` | `61df003` | `IPluginAttachment` / `IActivationContext.Attach` ABI |
| `rook` | `fae0e05` | plugin ownership, module attach, game-status owners, baselines |
| `rook-modules` | `44edb09` | recipes provider-driven; `loaders`, `thunderstore`, `Re.GameFamilies.Content` |
| `rook-games` | `3e296e1` | game status and netplay/browser owners |
| `rook-registry` | `ab90045` | separate `loaders` / `thunderstore` staging namespaces |

Evidence at those commits (the commits are the slice, not a claim about later HEADs):

- `rook-core/gate.sh`: 60 passed.
- `rook-games/gate.sh`: green.
- `rook-modules/gate.sh`: 725 tests, 13 manifests.
- `rook/gate.sh`: 2166 passed, 0 skipped, `BUILD-STAMP ... dirty no`.
- `rook/workspace/verify.sh`: 5 repositories green, contracts/docs/friction current.
- Registry source quality: 17 registries, 20 modules, 0 errors.

## What is genuinely done

- `Re.Module.Recipes` C# production code contains no `BepInEx`, `MelonLoader`, `Thunderstore`,
  `LoaderFamilies.Find|Require|All`, or source-family switch. The check is part of the slice.
- `LoaderFamily` owns the primitive, family, profile primitive/variant, profile content root and
  directories, preloader, base roots, log paths, config roots and config seed. `ILoaderFamilyProvider`
  is the compiled contribution contract.
- `Re.GameFamilies.Content` owns `PackageSourceDescriptor`, `IPackageSourceProvider`,
  `IPackageSource` and `PackageSourceRegistry`; search, resolve, download, catalog and content-id
  prefix are source facts.
- `Re.Module.Loaders` publishes BepInEx 5/6 and recursive MelonLoader.
  `Re.Module.Thunderstore` publishes the Thunderstore source and generated catalog.
- `RecipesModule` resolves both registries from `ModuleServices`; absent providers keep cards
  inspectable and refuse effectful operations with diagnostics.
- A provider registration can attach to a plugin: disable, failed activation and live-import
  retirement suspend it; re-enable resumes the same handle; a generation unload disposes it.
- Game statuses and netplay/browser registrations name their owning product plugin in the game
  modules. `ModuleTestHost` follows the same composition.

## Remaining gaps

### P0 — official registry release is not proven

The source tree and registry quality are green, but the release path is not. The signed child and
root documents have not been regenerated for `loaders` / `thunderstore`; only staging entries and
ignored package archives exist. `rook-registry/scripts/gate.sh` without a complete staged set is red
because `dev`/`drg`/`hytale` packages are absent; with `RL_BINARY` the native package gate requires
every staged archive.

Acceptance:

- `loaders`, `thunderstore` and `recipes` archives are packaged and staged in their own namespaces.
- `registries/loaders/registry.json`, `registries/thunderstore/registry.json` and the root index are
  rebuilt and signed with the official registry key.
- The recipes entry resolves `loaders >= 0.1.0-pre` and `thunderstore >= 0.1.0-pre` from the
  generated index, not just from the source staging copy.
- `RL_BINARY=... rook-registry/scripts/gate.sh` is green on the complete staged set.
- An install smoke loads the three modules through the actual registry source and reports no ABI or
  dependency error.

### P1 — generator still shares Recipes internals

`Re.Tool.EcosystemSync` reads `Re.Module.Recipes.PackVocabulary` and `GamePack` through
`InternalsVisibleTo`. Moving the strings out did not create a public generator contract.

Acceptance:

- `GamePack`, its nested pack records, `PackVocabulary` and the pack-index models live in a public
  shared contract assembly (or a public `Re.Module.Recipes.Contracts` surface).
- `Re.Tool.EcosystemSync` references only that contract; remove its `InternalsVisibleTo` from
  `Re.Module.Recipes.csproj`.
- A test project that references only the shared contract can construct, validate and serialize a
  pack without referencing the Recipes assembly.
- Pack bytes and schema version stay unchanged.

### P1 — provider registries have no provider-level policy

`LoaderFamilyRegistry` and `PackageSourceRegistry` are mutable services in one `ModuleServices`
bag. There is no provider contract version, trust/eligibility, owner or per-provider diagnostic.

Acceptance:

- Each provider has a descriptor with owner, contract version and source/family identity.
- Registration goes through the generic keyed registry with duplicate/conflict diagnostics.
- A provider with an incompatible contract version is refused with a typed diagnostic.
- The service remains a typed registry, not a new broker point: the generator must still see it.
- `recipes` refuses effectful packs whose selected provider failed admission, while still listing
  the pack.

### P2 — shared loader defaults still name BepInEx

`LoaderOptions` defaults its preloader/config path to BepInEx, `ContentProfileOptions` defaults its
content root to `BepInEx`, and `LoaderArchive` still carries BepInEx-shaped assumptions.
`LoaderFamily.ProfileContentRoot` and `ConfigRelativePath` also default to BepInEx values.

Acceptance:

- A family descriptor supplies every path/root fact; defaults are empty or required, not BepInEx.
- A custom family test uses no BepInEx path and still validates, installs and creates a profile.
- `LoaderArchive` has no family-specific switch; only descriptor-provided roots and markers.
- Existing first-party providers explicitly set the old values, so pack bytes and behavior stay
  unchanged.

### P2 — ownership is not validated at the module boundary

`IActivationContext.Attach` and `IModuleBuilder.Attach` have no-op defaults. A host that does not
implement attachments silently leaves a contribution live, and `ModuleConformance` does not record
an attachment owner. `AddGame(status, owner)` does not verify that the owner belongs to the same
module.

Acceptance:

- `LauncherModuleLoader` rejects an attachment owner that is not a plugin declared by the same
  module, with a module diagnostic, before composition commits it.
- `ModuleConformance` records game owners and attachments and fails a conformance run that names an
  unknown owner.
- A host capability or test asserts whether attachment is supported; an unsupported host cannot
  silently claim lifecycle ownership.
- Account/share providers remain explicitly generation-scoped until they have a real plugin owner,
  or gain an owner overload and the same validation.

### P3 — integration coverage for the full module set

Current tests cover the contracts and units, not the real `loaders + thunderstore + recipes` load
order.

Acceptance:

- A full module-set test loads providers before recipes, gets a trusted pack vocabulary, and sees
  the cards.
- Disabling `loaders` and/or `thunderstore` keeps cards visible and refuses effectful commands with
  the provider-specific diagnostic; re-enabling restores them without rebuilding the module.
- Disabling a product plugin hides its game card, netplay adapter and browser; re-enabling restores
  the same instances.
- Duplicate provider primitives/source kinds are visible in `module list --health`.

## Decisions to preserve

- Loader families and package sources are **compiled providers**, not pack install-rule JSON.
- There is no `IExtensionPoint<T>` for recipes loader/source in this slice. A broker point without a
  generator-visible provider would be a dead declaration.
- The pack schema stays data-only. A new family requires a compiled provider and a pack that names
  its primitive; do not widen the schema into scripts or arbitrary install rules.
- `loaders` and `thunderstore` own separate registry namespaces. Do not put their entries under
  `registries/recipes`.
- Account/share contributions without an owning plugin stay module-generation scoped. Do not invent
  a plugin owner to make the lifecycle look uniform.
- Do not run two `dotnet` gates in the same tree concurrently; the workspace build lock is
  mandatory across sibling repositories.

## Verification commands

Run the owning gate once after the last edit, never in parallel with another gate:

```bash
./rook-core/gate.sh
./rook-modules/gate.sh
./rook-games/gate.sh
./rook/gate.sh
./rook/workspace/verify.sh
python3 rook-registry/scripts/check-quality.py
# After staging packages:
RL_BINARY=../rook/artifacts/rl-publish/rl ./rook-registry/scripts/gate.sh
```

A green source gate is not a green registry release. Record both results separately.
