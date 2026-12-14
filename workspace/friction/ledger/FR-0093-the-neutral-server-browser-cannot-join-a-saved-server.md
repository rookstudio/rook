# FR-0093: The neutral server browser cannot join a saved server

- **Status:** fixed
- **Severity:** p2
- **Area:** game/minecraft
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftServerBrowserTests.cs
- **Guard:** test: rook-games/games/ss14/tests/Re.Module.SS14.Tests/SS14ModuleSurfaceTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/ServerBrowserCommandTests.cs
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

## Resolution

The server-browser contract now has an optional `IServerBrowserJoin` beside the read-only
`IServerBrowser`, with `ServerBrowserJoinRequest`, `LauncherServerJoin`, typed
`ServerBrowserErrorCodes` and a `CanJoin` flag on `LauncherServerBrowserView`. The neutral
`re.platform/servers.join` command resolves the browser (named game or sole browser), validates the
returned plan and exposes the game's `LauncherNextCommand` without launching, installing or
contacting a server. `MinecraftServerBrowser` joins a saved `servers.dat` row by row id or parsed
address and returns an `instance launch --server --port --allow-launch` command; `SS14ServerBrowser`
joins cached hub, favorite and history rows and returns an `ss14 play` command carrying the
requested consent flags. Matching the type `LauncherServerJoin` means no game builds a private
command string.

## Prevention

`MinecraftServerBrowserTests` covers the saved-row join command, address resolution and
unknown/ambiguous/malformed refusals; `SS14ModuleSurfaceTests` covers cached hub/favorites/history
joins and typed refusals without network or process side effects; `ServerBrowserCommandTests`
covers `CanJoin`, browser resolution, plan validation and refusal-code preservation.
