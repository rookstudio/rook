# FR-0170: Generic Recipes module directly depended on the Steam toolkit
- **Status:** fixed · **Severity:** p1 · **Area:** module/recipes · **Found:** 2026-12-15 · **Fixed:** 2026-12-15
- **Guard:** test: rook-modules/tests/Re.Module.Steam.Tests/SteamModuleTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/PackCatalogTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/modules/Re.Module.Recipes/RecipeRuntime.cs`
- **Symptom:** `Re.Module.Recipes`, a game-neutral module for data-driven packs, referenced `Re.Steam` directly and called `SteamEnvironment.Discover`, `SteamClient.LaunchSpec/LaunchAsync`, `SteamApp`, `RecipeRuntime.SteamAppId`…
- **Cause:** Recipes was built around the first store that existed (Steam) and imported the provider toolkit directly instead of resolving a provider-owned store integration through a generic contract.
- **Resolution:** Added the generic `IStoreIntegration`/`StoreIntegrationRegistry` contract and `IModuleBuilder.AddStoreIntegration` staged through the loader; every composition seeds a registry and module-test host exposes it.
- **Prevention:** Recipe tests provide store adapters through the generic registry and include a non-Steam fake store driving discover/handoff/env/capture/identity, proving the seam is not a renamed Steam path.
