# FR-0221: Game client downloads conflated with offline ownership
- **Status:** fixed · **Severity:** p1 · **Area:** module/accounts · **Found:** 2026-12-25 · **Fixed:** 2026-12-25
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftLaunchOverrideTests.cs
- **Source:** `rook-games/games/minecraft/modules/Re.Module.Minecraft/MinecraftLicense.cs`
- **Symptom:** An alternative provider could launch an installed client but could not prepare a new instance without claiming an official licence.
- **Cause:** Installation and offline launch shared one ownership check.
- **Resolution:** Distinguish client download support, online sessions and offline ownership using provider capabilities. Do not select providers by name in the game.
- **Prevention:** Exercise a fresh install and online launch with an alternate provider while denying offline use and session-only downloads.
