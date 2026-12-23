# FR-0177: Fullscreen Play could show the desktop sidebar and title bar
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/LibraryDiscoverHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/Views/MainWindow.Gamepad.cs`
- **Symptom:** Couch mode filled the monitor but kept desktop navigation visible. Opening game details also ended the couch session.
- **Cause:** A notification of the old window state during a fullscreen request was treated as an exit. Hiding the shelf was treated as leaving Play even when game details replaced it.
- **Resolution:** Separate the fullscreen request from the couch session, react to transitions out of fullscreen and keep game details in the same session until the player returns.
- **Prevention:** Enter Couch mode, open game details and go back twice. The first Back must keep the sidebar hidden; the second must restore both the previous window state and navigation.
