# FR-0216: Modpacks with downloadable resource packs failed at install
- **Status:** fixed · **Severity:** p2 · **Area:** game/minecraft · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftPackLifecycleTests.cs
- **Source:** `rook-games/games/minecraft/src/Re.Eco.Minecraft/Packs/PackGenerationSteps.cs`
- **Symptom:** A Modrinth pack could finish downloading the game and mods, then fail with `capability.sealed` on its two resource packs.
- **Cause:** Repeatable reconciliation tried to take ownership of files in the player's protected folders.
- **Resolution:** Fetch and verify the assets in generation storage. On pack activation add only missing ZIPs through the game content manager.
- **Prevention:** Exercise both resource and shader pack delivery, then reapply with a local edit and verify that it survives.
