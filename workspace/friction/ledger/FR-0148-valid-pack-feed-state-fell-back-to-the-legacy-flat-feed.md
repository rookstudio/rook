# FR-0148: Valid pack-feed state fell back to the legacy flat feed

- **Status:** fixed
- **Severity:** p1
- **Area:** module/content
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipePackFeedTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/modules/Re.Module.Recipes/RecipePackFeed.cs`

## Symptom

If the active generation directory named by a valid `feed.json` was missing, the runtime silently
loaded the older flat legacy feed when it still existed, even though the doctor reported that
embedded packs remained in use. Updates then refused the missing active generation while runtime
had already rolled back packs.

## Cause

`PackFeedLayout.ActiveDirectory` and `ActiveGeneration` fell through to the legacy flat index
whenever the active generation lookup failed, without distinguishing a malformed state file from a
valid state pointer naming a missing generation.

## Resolution

A valid state pointer with a missing active generation now resolves to the empty directory and
reports no active generation, so embedded packs remain in use and update/rollback refuse with the
missing-generation diagnostic. A malformed state file still falls back to the legacy flat feed and
is reported by the doctor.

## Prevention

`RecipePackFeedTests` writes a valid state pointing at a missing generation beside a legacy feed and
asserts the active directory is empty and an update is refused; `rook-modules/gate.sh` runs it.
