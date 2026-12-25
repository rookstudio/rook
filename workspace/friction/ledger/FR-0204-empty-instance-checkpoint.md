# FR-0204: The first mod install required files in an empty instance
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/desktop · **Found:** 2026-12-23 · **Fixed:** 2026-12-23
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftModuleTests.cs
- **Source:** `rook-games/games/minecraft/modules/Re.Module.Minecraft/MinecraftReadiness.cs`; `rook-games/games/minecraft/modules/Re.Module.Minecraft/MinecraftBackupGame.cs`
- **Symptom:** Installing the first mod in a new instance failed because there was nothing to checkpoint.
- **Cause:** A descriptor alone advertised a restorable target even when no user files or mods existed.
- **Resolution:** The provider checks for restorable data and binds the backup set to the exact instance. Checkpoint failures still stop the operation.
- **Prevention:** Exercise two instances, nested configuration, empty directories and the first disabled mod. Only the instance with files offers a checkpoint.
