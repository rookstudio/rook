# FR-0032: Content apply reported success before deployment

- **Status:** fixed
- **Severity:** p2
- **Area:** game/content
- **Found:** 2026-12-10
- **Fixed:** 2026-12-10
- **Guard:** test: rook-games/games/drg/tests/Re.Module.Drg.Tests/DrgContentTests.cs
- **Source:** `rook-games/games/drg/modules/Re.Module.Drg/DrgContentGame.cs`

## Symptom

DRG's first platform content apply wrote the active profile and content-addressed library, returned
`Applied: true`, and named `rl drg mods apply --allow-write` as the next command. The game's actual
integration pak was not built, so a caller could believe content was playable when it was only
staged.

## Cause

The content adapter stopped at the mods service's `AddAsync` mutation. The deployment step lived in
a separate command, and the adapter treated profile content as the whole effect.

## Next

Apply must perform the game's deployment step, and a failed deployment must not leave the profile
changed.

## Resolution

DRG content apply now refuses while the game is running, adds the resolved closure, rebuilds the
integration pak through `DrgMods.ApplyAsync`, and restores the previous profile document if
deployment fails. The result points at `rl drg play --allow-launch`, not at another apply command.

## Prevention

`DrgContentTests` injects the deployment seam, proves it is called exactly once, and proves a failed
deployment restores the profile document. The production constructor uses the real mods service.
