# FR-0203: Game actions confused the selected instance with the game’s default
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/desktop · **Found:** 2026-12-23 · **Fixed:** 2026-12-23
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/GameWorkspaceTabsHeadlessTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftSurfaceTests.cs
- **Source:** `rook/src/Re.Module.Contracts/Product/SurfaceContracts.cs`; `rook/apps/desktop/Rook.Desktop.App/Composition/ShellLayout.cs`
- **Symptom:** Selecting a different instance could still present settings for the active instance. A game-wide section did not distinguish its rows by target.
- **Cause:** A game id identifies the owner, not the instance. Resolving by section order can route a write to an unrelated target.
- **Resolution:** Providers tag instance-specific actions with TargetId and pin the form revision to that instance. The host matches the exact pair and only falls back to explicitly game-wide actions.
- **Prevention:** Select between rows for the same game and edit the group of a non-active instance without changing the default or its settings.
