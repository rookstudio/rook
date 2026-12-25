# FR-0207: A shared installation is not an instance grid
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/GameWorkspaceTabsHeadlessTests.cs
- **Source:** `rook/src/Re.Module.Contracts/Product/GameWorkspaceLayout.cs`; `rook/apps/desktop/Rook.Desktop.Core/GameWorkspace/GameWorkspaceComposer.cs`
- **Symptom:** Every game opened the same instance page and a compatibility install could obscure its own profiles.
- **Cause:** The shell selected both the opening page and the meaning of the target picker without consulting the game.
- **Resolution:** Games supply preferred target kind, page order, creation fields and display facts. The host resolves them against actual targets and available content.
- **Prevention:** Open a profile-based game with an install alias and a repeated slot, verify its content opens first, then switch to its grouped shelf and check that the alias is absent.
