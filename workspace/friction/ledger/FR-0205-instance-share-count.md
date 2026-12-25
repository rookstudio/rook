# FR-0205: The instance share dialog reported an empty profile for active mods
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftShareNetplayTests.cs
- **Source:** `rook-games/games/minecraft/modules/Re.Module.Minecraft/MinecraftShareGame.cs`; `rook-games/games/minecraft/modules/Re.Module.Minecraft/MinecraftReadiness.cs`
- **Symptom:** A shared profile contained an active mod but the game menu reported zero items.
- **Cause:** The share adapter counted active files while the game target supplied the default count.
- **Resolution:** Both projections use the same active pack or mod generation. The form names the game and version rather than an internal target type.
- **Prevention:** Compare the instance count against the captured manifest for an active mod, independent of the requested mod list.
