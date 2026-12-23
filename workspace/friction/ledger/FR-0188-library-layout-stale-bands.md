# FR-0188: Library kept the old cards under a new layout
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/LibraryDiscoverHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.Library/LibraryView.axaml.cs`
- **Symptom:** Posters stayed wide and the table header appeared above a grid of cards.
- **Cause:** The view only rebuilt bands when the installed rows changed. Reusing identical rows suppressed that notification even when the presentation changed.
- **Resolution:** Process batched property changes and compare the row set, layout, column count, caption position and recent group before replacing bands. Width-only changes update shared metrics.
- **Prevention:** Switch all four layouts in one mounted library and check the rendered rows and cover proportions without a catalog change or resize.
