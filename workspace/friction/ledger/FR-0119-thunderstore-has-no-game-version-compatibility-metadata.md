# FR-0119: Thunderstore has no game-version compatibility metadata

- **Status:** open
- **Severity:** p2
- **Area:** module/content
- **Found:** 2026-12-13
- **Source:** `rook-modules/libs/Re.GameFamilies.Thunderstore/ThunderstoreResolver.cs`; `rook-modules/modules/Re.Module.Recipes/RecipeContent.cs`; `rook/src/Re.Module.Contracts/Product/ContentContracts.cs`

## Symptom

`ContentPolicy.LatestCompatible` and `IContentUpdate.CheckAsync` resolve the newest Thunderstore
release. Thunderstore package metadata exposes versions and package dependencies, not the game
build or loader range a release supports. A content update can therefore move to a release that
runs only on a newer game build, and the recipe runtime cannot refuse it as incompatible.

## Cause

The pinned ecosystem snapshot has no per-package game-version constraints, and the Thunderstore
client does not publish a compatibility range. The recipes pack schema selects a loader and a game
but has no compatible-version field, so a truthful compatibility check would require a reviewed
data source that does not exist today.

## Next

Add a compatibility fact only from a family source that has been tested against real releases
(for example a curated offline range or a provider that publishes it), then make
`LatestCompatible` and the update check use that fact. Until then, label the policy as latest and
keep exact profile pins, loader-requirement validation and file verification as the safety net;
do not infer compatibility from a version string.
