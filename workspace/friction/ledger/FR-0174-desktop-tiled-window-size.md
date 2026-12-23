# FR-0174: Changing routes resized tiled desktop windows
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/PreferencesThemeHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/Views/MainWindow.axaml`
- **Symptom:** On niri, switching from Library to Modules resized a tiled 1217×998 window to 1298×818, including the client frame.
- **Cause:** Stored startup dimensions remained bound to live window geometry while navigation refreshed preferences. The client frame also reserved space inside the compositor tile.
- **Resolution:** Restore the initial dimensions once. Leave subsequent sizing to the window manager and avoid a second frame on Linux.
- **Prevention:** Resize the live window independently of preferences before navigating to Modules and check that the new dimensions survive the route change.
