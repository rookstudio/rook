# FR-0191: A captured module row flashed on pointer exit
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/SurfaceNavigationHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/Views/SurfaceSectionsView.axaml`
- **Symptom:** Dragging a held pointer off an informational row in Steam left a bright rectangle.
- **Cause:** The hover rule stopped matching during capture. The pressed presenter could still pick up a translucent fill from the underlying theme, even though ordinary pointer entry and exit were covered.
- **Resolution:** Keep pressed and disabled fills on the same opaque palette as selection, hover and rest. Use the existing button opacity for press feedback.
- **Prevention:** Press an unselected row, drag outside, release there, then check disabled and keyboard-focused states against actual presenter colors.
