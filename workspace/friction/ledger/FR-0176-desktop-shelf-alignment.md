# FR-0176: The last recent game was clipped after resizing the library
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/LibraryDiscoverHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.Library/LibraryView.axaml.cs`
- **Symptom:** The right edge of a cover disappeared at some window widths. Widening the window on the last page left parts of two games visible at opposite edges.
- **Cause:** The grid rounded each column's width before positioning its children. The carousel also retained a pixel offset calculated for the previous width.
- **Resolution:** Keep fractional column widths and realign the carousel to its leading game when its viewport or extent changes.
- **Prevention:** Page to the last game, resize without changing the number of columns and check the cover's right edge against the library bounds.
