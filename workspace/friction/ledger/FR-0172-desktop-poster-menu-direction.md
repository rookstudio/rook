# FR-0172: Poster options reversed the reading direction of the game menu
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/LibraryDiscoverHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.Library/LibraryView.axaml`
- **Symptom:** The same game's menu read left to right on right-click but right to left when opened from the poster's options button. Icons, labels and the preview arrow switched sides.
- **Cause:** Reversing the reading direction to reorder two buttons also changed the direction inherited by their popups. A screenshot of a closed menu could not expose the difference.
- **Resolution:** Place the buttons in explicit columns. Their order can vary by layout without changing the reading direction of the content they open.
- **Prevention:** The headless library test opens a real poster menu with the pointer and keyboard and compares its reading direction to the host window's.
