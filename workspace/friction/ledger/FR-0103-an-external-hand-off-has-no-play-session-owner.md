# FR-0103: An external hand-off has no play-session owner

- **Status:** fixed
- **Severity:** p2
- **Area:** game/drg
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Application.Tests/Play/ExternalPlaySessionRunnerTests.cs
- **Guard:** test: rook-games/games/drg/tests/Re.Module.Drg.Tests/DrgModuleHostTests.cs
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

## Resolution

The play contracts add `ExternalPlayWatch` and `IExternalPlaySessions`. The platform's
`ExternalPlaySessionRunner` begins an `External` session through `IPlayTracker`, persists a
hash-named watch sidecar under the runtime `external-sessions` directory with the process evidence,
reconciles observations on each daemon tick (heartbeat while present, `Exited` after the grace
window, `Abandoned` with no elapsed time if never observed) and supports an explicit `StopAsync`.
DRG starts a watch after Steam accepts an `external-handoff`, observing the declared DRG process
names, and reports a warning without failing the accepted hand-off if recording fails; refusals do
not start a watch. The daemon play-stats loop reconciles external watches, so the session and its
playtime feed `IPlayStats`.

## Prevention

`ExternalPlaySessionRunnerTests` covers begin/heartbeat/finish, grace, abandoned watches, explicit
stop, restart durability and rejection of empty evidence; `DrgModuleHostTests` asserts an accepted
hand-off starts an external watch, a refusal does not, and a recording failure warns without
failing the launch.
