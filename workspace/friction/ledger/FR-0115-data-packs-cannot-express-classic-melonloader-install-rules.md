# FR-0115: Data packs cannot express classic MelonLoader install rules or another loader family

- **Status:** fixed
- **Severity:** p2
- **Area:** module/content
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/CustomLoaderProviderTests.cs
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/LoaderInstallPlanTests.cs
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/ProfileOrderTests.cs
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/LoaderFamilyRegistryTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/MelonLoaderTests.cs
- **Source:** `rook-modules/libs/Re.GameFamilies.Recipes/GamePack.cs`; `rook-modules/libs/Re.GameFamilies.Loaders/LoaderFamilies.cs`; `rook-modules/modules/Re.Module.Loaders/LoadersModule.cs`; `rook-modules/registries/thunderstore/modules/thunderstore.json`

## Symptom

The generated catalog lists 412 Thunderstore games, but 96 have no pack. Classic MelonLoader games
are marked `install-rules`, and Northstar/Shimloader/other loader families are marked `loader`.
They cannot be turned into packs by adding data, even though the runtime already installs
recursive MelonLoader and BepInEx packages, so a whole catalog tier stays status-only.

## Cause

The pack schema selects fixed compiled primitives and forbids install-rule data or paths. Classic
MelonLoader needs per-community placement rules, and another loader family needs its own archive
layout and allowlist; both are compiled family behavior, not pack fields. A data pack can only pick
an existing primitive, so adding these games requires runtime code and a reviewed loader mapping.

## Resolution

Compiled loader-family primitives now live behind `ILoaderFamilyProvider` and
`LoaderFamilyRegistry.FromProviders`: `LoaderFamily` owns the archive dialect, install rules,
profile primitive/layout, activation writes and owned roots. `Re.Module.Loaders` provides
BepInEx 5/6, recursive and classic MelonLoader, Northstar, GDWeave and Shimloader families.
`Re.Module.Recipes` consumes the registry and has no family switch; packs still select a compiled
primitive and carry no install-rule language, allowlists or paths.

## Prevention

`CustomLoaderProviderTests` proves a provider-supplied family drives the Recipes install chain and
profile activation without editing Recipes; `LoaderInstallPlanTests` covers prioritized compiled
rules, explicit choices and path validation; `ProfileOrderTests` covers profile schema and load
order behavior; `LoaderFamilyRegistryTests` covers provider composition, contract-version refusal
and removal; `MelonLoaderTests` covers the classic/recursive MelonLoader descriptors and embedded
pack.
