# FR-0093: The neutral server browser cannot join a saved server

- **Status:** open
- **Severity:** p2
- **Area:** game/minecraft
- **Found:** 2026-12-13
- **Source:** `rook/src/Re.Module.Contracts/Product/ServerBrowserContracts.cs`; `rook-games/games/minecraft/modules/Re.Module.Minecraft/MinecraftServerBrowser.cs`; `rook-games/games/ss14/modules/Re.Module.SS14/SS14ServerBrowser.cs`

## Symptom

`rl servers --game eco:minecraft` lists the saved `servers.dat` rows, but a row cannot be joined.
The person must copy the address into the game UI or a separate launch route. The same read-only
browser shape is what SS14 and other games publish, so every game either omits join or grows its own
browser.

## Cause

`IServerBrowser` is deliberately read-only and `LauncherServerBrowserView` has no join request.
There is no platform route from a browser row to the owning game's launch surface, and adding one
inside a game would duplicate the browser and start a process behind the platform's back.

## Next

Add an optional join request to the browser contract that resolves to the game's launch route; the
browser still never starts a process itself. Cover a Minecraft saved row and the SS14 hub cache so
the hand-off is typed rather than a per-game command string.
