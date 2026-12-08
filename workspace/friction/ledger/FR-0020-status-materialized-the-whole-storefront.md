# FR-0020: Status materialized the whole storefront

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/status
- **Found:** 2026-12-08
- **Fixed:** 2026-12-08
- **Guard:** test: rook/tests/Re.Cli.Tests/PlatformStatusCommandTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeModuleTests.cs
- **Commit:** rook@6ea2170
- **Commit:** rook@b913e4d
- **Commit:** rook-modules@52d3679
- **Source:** status review, 2026-12-08; no public issue

## Symptom

`rl status` rendered 318 logo cards in about 5.5 seconds and read as a storefront, not a status
command. The recipes provider inspected all 316 catalog packs before filtering to installed games.

## Cause

Status treated the full catalog as presentation input: every provider materialized every item, and
the surface rendered an image per card.

## Resolution

The provider filters to local games before inspection and uses a cheap appmanifest/layout check.
The surface collapses passive storefront rows into a compact action table without images.

## Prevention

`PlatformStatusCommandTests` locks the compact status shape. `RecipeModuleTests` asserts that the
provider returns no cards when no local game is installed; it does not count discovery probes, so
the filter-before-inspection order is not directly guarded yet.
