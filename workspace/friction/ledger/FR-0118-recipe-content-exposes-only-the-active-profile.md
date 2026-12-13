# FR-0118: Recipe content exposes only the active profile

- **Status:** open
- **Severity:** p2
- **Area:** module/content
- **Found:** 2026-12-13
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

## Next

Add profile-scoped content instances with a stable id such as `<pack>/<profile>`, keep `install`
as the active-profile alias, and return one `ContentProfile` per profile. Then route apply,
enable and update by the requested instance. Do not invent a duplicate id that makes two games
ambiguous; the platform's content resolver must still require `--game` when needed.
