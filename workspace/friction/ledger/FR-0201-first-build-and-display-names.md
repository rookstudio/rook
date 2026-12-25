# FR-0201: The first build was unreachable and display names were used as storage ids
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-23 · **Fixed:** 2026-12-23
- **Guard:** test: rook/tests/Re.Application.Tests/Product/GameTargetRegistryTests.cs
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/GameWorkspaceChangesHeadlessTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftModuleTests.cs
- **Source:** `rook/src/Re.Application/Product/GameTargetRegistry.cs`; `rook/apps/desktop/Rook.Desktop.App/ViewModels/WorkspaceActions.cs`; `rook-games/games/minecraft/modules/Re.Module.Minecraft/MinecraftReadiness.cs`
- **Symptom:** A fresh game offered no build creation until an instance existed. A versioned build named North failed with a storage identifier error.
- **Cause:** The fallback global target omitted its owner's creation capability. The instance adapter reused user-facing names as filesystem identifiers.
- **Resolution:** Derive creation availability from the lifecycle on fallback targets. Send the requested version with new instances and derive a safe identifier in the game module while preserving the name.
- **Prevention:** Cover the first-target lifecycle, creation kind and version forwarding, and round-trip mixed-case, existing valid and Cyrillic build names through the game adapter.
