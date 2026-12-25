# FR-0213: A catalog project and its installed file can have different ids
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/GameWorkspaceCatalogHeadlessTests.cs
- **Guard:** test: rook-games/games/drg/tests/Re.Module.Drg.Tests/DrgContentCatalogMetadataTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftContentModProfileTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/ViewModels/GameWorkspaceScreenViewModel.Catalog.cs`
- **Symptom:** A catalog could offer an installed project a second time, especially for disabled files and game-owned local ids.
- **Cause:** A file id is stable within a profile but need not be a provider project selector.
- **Resolution:** Project the game-supplied catalog id alongside the local id for the inspected profile and category. Never use display names for membership or installation.
- **Prevention:** Search after installing a file with a different local id and ensure another category with the same id is still eligible. Match renamed pack files by official project coordinates, not lookalike paths on arbitrary mirrors.
