# FR-0077: An active dependency alternative still enabled the installed primary

- **Status:** fixed
- **Severity:** p2
- **Area:** game/rimworld
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook-games/games/rimworld/tests/Re.Eco.RimWorld.Tests/RimWorldWorkspaceTests.cs
- **Source:** `rook-games/games/rimworld/src/Re.Eco.RimWorld/RimWorldWorkspace.cs`; `RimWorldContentGame.cs`

## Symptom

A mod declared a dependency with `alternativePackageIds`. With the alternative already active and
the primary installed but inactive, `mods enable A` enabled the primary too, `mods deps` filed the
primary as inactive, and the content plan proposed the redundant package. The sorter, which checked
the active set, considered the dependency satisfied, so the surfaces disagreed.

## Cause

Auto-enable and the dependency report selected the first *installed* id, not the first *active* id.
A second closure bug skipped queueing an already-active dependency, so its own inactive
dependencies were never reached after a profile apply or manual ModsConfig edit.

## Resolution

Selection now prefers an active id among the dependency's alternatives and only falls back to an
installed variant. The closure always enqueues the satisfying id, so it walks through already-active
mods to their inactive dependencies.

## Prevention

`AnActiveAlternativePreventsEnablingTheInstalledPrimary` requires no auto-enable, no inactive entry
and no primary in the active list. `AutoEnableWalksThroughAnAlreadyActiveDependency` requires the
inactive transitive dependency to be enabled when the middle mod was already active.
