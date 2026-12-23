# FR-0189: Module rows flashed grey on pointer movement
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/SurfaceNavigationHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/Views/SurfaceSectionsView.axaml`
- **Symptom:** Moving down the Steam list left a trail of bright grey rows in dark mode.
- **Cause:** The button presenter interpolated from an opaque dark surface to a translucent white overlay. Intermediate colors were brighter than either rendered endpoint.
- **Resolution:** Use opaque surface colors at both ends of the transition and retain the accent border for selection and keyboard focus.
- **Prevention:** Move the pointer between selected and unselected module rows and check the actual presenter brushes on hover and exit.
