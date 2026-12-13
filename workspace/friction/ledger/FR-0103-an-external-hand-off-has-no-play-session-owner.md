# FR-0103: An external hand-off has no play-session owner

- **Status:** open
- **Severity:** p2
- **Area:** game/drg
- **Found:** 2026-12-13
- **Source:** `rook-games/games/drg/src/Re.Eco.Drg/DrgLaunch.cs`, `rook/src/Re.Module.Contracts/Product/LauncherContract.cs`, `rook-games/games/drg/modules/Re.Module.Drg/DrgGameStatus.cs`

## Symptom

DRG launches through Steam (`steam -applaunch 548430`), so Rook never owns the process. There is no
session start, watcher or finish, and the game's `IPlayStats`/`IPlayTracker` surface stays at zero
even after hours of play. The same is true for every external-launcher hand-off (HoYoPlay, Steam
hand-offs in other slices). The capability vocabulary problem is tracked separately in FR-0094;
this entry is about the missing session owner.

## Cause

`PlaySessionSources.External` and `PlayTrackingModes.External` exist as vocabulary, but no platform
component starts an `External` session for a `ProcessOwnership.Handoff` launch, observes the Steam
app or its process, and finishes the session. A game module cannot do this itself without reading
Steam user config or guessing from the process table, and `IGameStatus` has no session seam to
report one. `DrgLaunch` returns "external-handoff" and stops.

## Next

Add a platform-owned external session runner: begin an `External` session when the hand-off is
accepted, watch the configured process/library evidence (or an explicit stop), finish it, and feed
`IPlayStats`. Migrate DRG, HoYo and the other Steam-hand-off games to it so playtime stops being a
per-game promise nobody can keep.
