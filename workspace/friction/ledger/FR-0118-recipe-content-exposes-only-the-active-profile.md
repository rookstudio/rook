# FR-0118: Recipe content exposes only the active profile

- **Status:** fixed
- **Severity:** p2
- **Area:** module/content
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeContentTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeCapabilitiesTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/ContentCommandTests.cs
- **Source:** `rook-modules/modules/Re.Module.Recipes/RecipeContent.cs`; `rook/src/Re.Module.Contracts/Product/ContentContracts.cs`

## Symptom

The platform content surface sees one `install` profile per recipe card. `IContentGame.ListProfilesAsync`
always reports the active profile, and `IContentApply`/`IContentEdit` act on that same active
profile. A person with several named profiles must leave `rl content ...` and use
`rl recipe profiles ...` to switch, create, export or import one. The platform cannot show the
inactive profiles at all.

## Cause

A card contributed exactly one platform instance (`install`) before the content adapter existed,
and 316 cards already share that id. Exposing each named profile would require a profile-scoped
instance id, a stable game/instance identity across providers, and a card model that does not
assume one selected instance. The `IThunderstoreProfiles` primitive has named profiles but the
platform contract currently resolves content by `(gameId, instanceId)`.

## Resolution

Recipe content now exposes every named profile as its own `ContentProfile` with the stable
canonical instance id `<pack>/<profile>`, and `ContentProfile.IsActive` marks the active profile.
`install` remains the active-profile alias; an omitted or alias instance resolves the active
profile only when unambiguous, while `resolve`, `apply`, enable/disable, reorder, sort, update
check/apply and captures parse and validate canonical ids and refuse unknown or foreign-pack
instances. A profile that fails to read is returned as a readable warning-bearing profile rather
than hiding the others, and when no profile exists the active fallback remains. The platform
content adapter resolves omitted instances through `GameInstanceResolver`, lets explicit `install`
select the single active profile in a multi-profile game, and still requires `--game` when two
games expose the same instance.

## Prevention

`RecipeContentTests` covers listing every profile with canonical ids and `IsActive`, unreadable
profile handling, no-profile fallback, requested-profile resolution, inactive-profile
apply/enable/reorder/sort/update isolation, `install` alias behavior and capture instance
resolution; `RecipeCapabilitiesTests` locks the card contract and conflict map; `ContentCommandTests`
covers `install` active-profile selection, omitted single-install resolution, named profiles and
cross-game ambiguity.
