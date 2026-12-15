# FR-0170: Generic Recipes module directly depended on the Steam toolkit

- **Status:** fixed
- **Severity:** p1
- **Area:** module/recipes
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook-modules/tests/Re.Module.Steam.Tests/SteamModuleTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/PackCatalogTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/modules/Re.Module.Recipes/RecipeRuntime.cs`

## Symptom

`Re.Module.Recipes`, a game-neutral module for data-driven packs, referenced `Re.Steam`
directly and called `SteamEnvironment.Discover`, `SteamClient.LaunchSpec/LaunchAsync`,
`SteamApp`, `RecipeRuntime.SteamAppId`, Steam environment variables and the Steam userdata
screenshot layout. `GamePack`/`PackGame` hardcoded `store.kind == "steam"`,
`steam.discover`/`steam.handoff` primitives and `steam-handoff` launch mode, and its module
manifest owned Steam root settings. `PackageGameCatalog` exposed `SteamAppId`. A second store
kind could not be consumed by Recipes without editing generic Recipes code, and a store module
change leaked into the generic module boundary.

## Cause

Recipes was built around the first store that existed (Steam) and imported the provider toolkit
directly instead of resolving a provider-owned store integration through a generic contract.
Pack validation encoded the concrete store rule instead of deriving store primitives/modes from
the declared store kind.

## Resolution

Added the generic `IStoreIntegration`/`StoreIntegrationRegistry` contract and
`IModuleBuilder.AddStoreIntegration` staged through the loader; every composition seeds a
registry and module-test host exposes it. `Re.Module.Steam` contributes a `SteamStoreIntegration`
owning Steam discovery/cache, handoff launch, env vars, Proton prefix, screenshot layout,
install evidence and `Re.Steam.SteamIdentity.AppKind`. `Re.Module.Recipes` no longer references
`Re.Steam` and resolves store integrations by pack store kind; packs keep using
`game.stores` and `<kind>.discover`/`<kind>.handoff`/`<kind>-handoff` generically, with legacy
numeric `appId` JSON accepted and persisted compatibly. Steam root settings moved out of the
Recipes manifest to the Steam module. A missing store integration leaves cards visible but
refuses store-dependent actions cleanly. `Re.Module.Recipes.csproj` has no Steam project
reference; generic pack catalog/tool models use store maps rather than `SteamAppId`.

## Prevention

Recipe tests provide store adapters through the generic registry and include a non-Steam fake
store driving discover/handoff/env/capture/identity, proving the seam is not a renamed Steam
path. Steam adapter tests cover app discovery, handoff command, environment, compatibility prefix
and capture roots. Pack validation tests cover generic store kinds while all existing embedded
packs still validate and behave identically for Steam.
