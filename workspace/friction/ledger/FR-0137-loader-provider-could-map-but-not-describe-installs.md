# FR-0137: A loader provider could map bytes but not describe an install

- **Status:** fixed
- **Severity:** p1
- **Area:** module/recipes
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/LoaderInstallPlanTests.cs
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/ProfileOrderTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/CustomLoaderProviderTests.cs
- **Source:** `rook-modules/libs/Re.GameFamilies.Loaders/LoaderFamilies.cs`; `rook-modules/modules/Re.Module.Recipes/RecipePackageService.cs`; `rook-modules/libs/Re.GameFamilies.Loaders/ProfileModels.cs`

## Symptom

A provider could register a loader family and a `Map` delegate, but it could not say which archive
dialect won, offer a headless choice, record a mod type, or render a load-order file. Recipes called
`Map` directly and wrote schema-1 packages with no install identity or choice record. A new loader
therefore needed either one universal guess or a Recipes edit; a family that needed an explicit
choice or an order document had no supported path.

## Cause

The first provider slice modeled a family as one mapper plus profile roots. Install plans were
implicit in the mapper return value, and the profile document was designed before install rules and
load order had consumers. The contract had no place to carry a deterministic rule id, a mod type, a
choice set or a family-generated profile file.

## Resolution

`LoaderFamily` now carries an ordered `InstallRules` chain, with the legacy `Map` kept as a fallback.
`LoaderInstallPlan` names a rule and mod type, returns exact files or explicit choice groups, and is
path-checked before any write. Recipes records `installRule`, `modType` and sorted `installChoices`
in profile schema 2 and replays the answers on update, export and share.

A family declares `SupportsLoadOrder` and an `ActivationWrites` callback. The profile stores a
complete `loadOrder`; `SetLoadOrder` refuses missing, extra, duplicate and disabled entries. The
callback receives the complete effective order and returns its own order file in the same journaled
write as `profile.json`. `recipe mods order` and the platform `IContentEdit` reorder/sort paths are
enabled only for a family that declares the capability.

## Prevention

`LoaderInstallPlanTests` pins priority selection, choice-required proposals, fallback mapping and
unsafe/duplicate plan refusal. `ProfileOrderTests` pins schema-1 normalization, complete-order
validation, reconciliation after disable and activation-file rewriting. `CustomLoaderProviderTests`
composes a non-BepInEx provider through the real recipes service: choice refusal, answered install,
persisted rule/mod type/choices and the activation order file are all asserted.
