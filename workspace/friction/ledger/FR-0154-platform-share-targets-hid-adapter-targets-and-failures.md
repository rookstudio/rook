# FR-0154: Platform share targets hid adapter targets and failures

- **Status:** fixed
- **Severity:** p1
- **Area:** module/sharing
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook/tests/Re.Sharing.Tests/ShareRobustnessTests.cs
- **Guard:** test: rook/tests/Re.Sharing.Tests/ShareAdapterBoundaryTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleShareGameTests.cs
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/src/Re.Sharing/ShareManager.cs`

## Symptom

`rl share targets` returned only platform targets whenever any existed, hiding every adapter-only
target such as Hytale instances and Recipes profiles. Hytale instances also omitted
`GameTargetCapabilities.Share`, so they never entered the listing at all. One adapter whose
`ListTargetsAsync` or `ShareGameRegistry.FindByTargetAsync` threw could remove other adapters'
results or abort a lookup instead of reporting a per-adapter error.

## Cause

`ListTargetsAsync` treated a non-empty platform list as authoritative and returned before asking
adapters. Adapter results were concatenated without a stable dedupe key, and `FindByTargetAsync`
called each adapter without isolating failures.

## Resolution

The listing now merges platform and adapter targets, deduplicating by case-insensitive
`(GameId, Id)` with platform targets winning, sorts deterministically and returns per-adapter
errors. `FindByTargetAsync` isolates each adapter failure. Hytale targets declare the `Share`
capability. Adapters such as Recipes and Hytale can now be listed beside platform instances.

## Prevention

`ShareRobustnessTests.ListTargetsMergesPlatformAndAdapterTargetsAndReportsErrors` and
`ThrowingTargetListDoesNotHideAnotherAdapter` lock the merge and error isolation;
`ShareAdapterBoundaryTests` covers the lookup boundary, and `HytaleShareGameTests` asserts the
capability. The launcher gate runs both suites.
