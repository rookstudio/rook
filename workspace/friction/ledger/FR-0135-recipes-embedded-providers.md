# FR-0135: Recipes embedded its loader families and package source

- **Status:** fixed
- **Severity:** p1
- **Area:** module/recipes
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/ProviderContractTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeModuleTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/MelonLoaderTests.cs
- **Source:** `rook-modules/modules/Re.Module.Recipes/GamePack.cs`; `RecipeRuntime.cs`; `RecipePackageService.cs`; `RecipeContent.cs`

## Symptom

Recipes called itself data-driven, but the engine named BepInEx, MelonLoader and Thunderstore
directly. Pack validation read the static `LoaderFamilies` list, source validation required
`source.kind == "thunderstore"`, and package resolution imported `Re.GameFamilies.Thunderstore`
types. A new loader family or content source could only arrive by editing Recipes and the
generator together, so the provider registry built for accounts/netplay/etc. was not used where
it matters most.

## Cause

The first implementation shipped the only first-party provider as code inside the engine. Loader
facts and package-source operations were treated as engine facts instead of contributions, and the
generator shared internals with the engine rather than consuming a provider contract.

## Resolution

Recipes consumes a `LoaderFamilyRegistry` and a `PackageSourceRegistry` from `ModuleServices`.
First-party loader families and Thunderstore live in `loaders` and `thunderstore` provider modules;
pack validation accepts any registered family/source kind; the generator selects providers
explicitly; profile shape, config seed and log parser facts live in the loader descriptor.

## Prevention

Guards:
- a custom loader-family provider validates and runs a pack end to end;
- a custom package source kind is accepted without naming Thunderstore;
- recipes loads with provider modules absent and reports a diagnostic instead of crashing;
- the production-code grep in the gate finds no `LoaderFamilies.Find|Require|All`,
  BepInEx/MelonLoader or Thunderstore implementation references in Recipes;
- the generator test uses the provider registry rather than the static built-in list.
