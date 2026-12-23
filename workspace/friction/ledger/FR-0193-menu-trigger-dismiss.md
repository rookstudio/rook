# FR-0193: Clicking a menu trigger reopened the dismissed popup
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/MenuToggleHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.Sdk/DesktopMenu.cs`
- **Symptom:** The second click on a menu button showed another menu instead of closing the existing one.
- **Cause:** The popup dismisses on pointer press, but the button opens on click after release. Checking whether the popup is still open at click time loses the identity of the dismissing gesture.
- **Resolution:** Track the triggering left-button gesture per window, not a time interval. Consume the reopen only for the same trigger and leave context clicks alone.
- **Prevention:** Exercise open, close, reopen, switching triggers, Escape and right clicks with real pointer events across shell and module menus.
