# FR-0119: Thunderstore has no game-version compatibility metadata

- **Status:** accepted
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

## Decision

Recipes truthfully reports `ContentVersionPolicies.Latest` instead of `LatestCompatible`, because
Thunderstore has no reviewed game-version compatibility source: its package metadata exposes
versions and package dependencies, not the game build or loader range a release supports, and the
recipes pack schema has no compatible-version field. Claiming compatibility from a version string
or guessing a range would be false. Exact profile pins, loader-requirement validation and file
verification remain the safety net; the policy and update check do not infer game-version
compatibility from package metadata.

The accepted cost is that an update can move to a release that runs only on a newer game build,
and the runtime cannot refuse it as game-version incompatible until a reviewed source exists.

Exit condition: a reviewed family compatibility source tested against real releases (a curated
offline range or a provider that publishes the range), after which the content policy and update
check may use that compatibility fact.
