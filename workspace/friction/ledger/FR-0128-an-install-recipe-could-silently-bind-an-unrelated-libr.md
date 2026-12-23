# FR-0128: An install recipe could silently bind an unrelated library entry
- **Status:** fixed · **Severity:** p1 · **Area:** module/install · **Found:** 2026-12-13 · **Fixed:** 2026-12-13
- **Guard:** test: rook-modules/tests/Re.Module.Library.Tests/LibraryInstallConflictTests.cs
- **Source:** `rook-modules/modules/Re.Module.Library.Install/LibraryInstaller.cs`
- **Symptom:** A recipe whose `game.id` matched an existing user or imported `LocalGame` installed its files and reported success, but bound the install to the unrelated card.
- **Cause:** `AddGameAsync` returned the existing id whenever any card with that id existed. It did not distinguish a card this recipe had created from a person-owned or other-recipe card.
- **Resolution:** Run and repair now preflight the recipe game id before any stage, download or journal write. A card is owned only when `Metadata.Source == "installer"` and `SourceId == recipe.Id`; any other owner refuses with `installer.game-conflict`.
- **Prevention:** `LibraryInstallConflictTests` covers a user card collision before files, a collision introduced between a failed install and repair, and the positive case where the recipe already owns its card.
