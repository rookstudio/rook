# FR-0093: The neutral server browser cannot join a saved server
- **Status:** fixed · **Severity:** p2 · **Area:** game/minecraft · **Found:** 2026-12-13 · **Fixed:** 2026-12-14
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftServerBrowserTests.cs
- **Guard:** test: rook-games/games/ss14/tests/Re.Module.SS14.Tests/SS14ModuleSurfaceTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/ServerBrowserCommandTests.cs
- **Source:** `rook/src/Re.Module.Contracts/Product/ServerBrowserContracts.cs`; `rook-games/games/minecraft/modules/Re.Module.Minecraft/MinecraftServerBrowser.cs`; `rook-games/games/ss14/modules/Re.Module.SS14/SS14ServerBrowser.cs`
- **Symptom:** `rl servers --game eco:minecraft` lists the saved `servers.dat` rows, but a row cannot be joined. The person must copy the address into the game UI or a separate launch route.
- **Cause:** `IServerBrowser` is deliberately read-only and `LauncherServerBrowserView` has no join request. There is no platform route from a browser row to the owning game's launch surface…
- **Resolution:** The server-browser contract now has an optional `IServerBrowserJoin` beside the read-only `IServerBrowser`, with `ServerBrowserJoinRequest`, `LauncherServerJoin`, typed `ServerBrowserErrorCodes` and a `CanJoin` flag on `LauncherServerBrowserView`.
- **Prevention:** `MinecraftServerBrowserTests` covers the saved-row join command, address resolution and unknown/ambiguous/malformed refusals; `SS14ModuleSurfaceTests` covers cached hub/favorites/history joins and typed refusals without network or process side effects…
