# FR-0179: A connected gamepad looked disconnected in Play
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/LibraryDiscoverHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/Views/MainWindow.Gamepad.cs`
- **Symptom:** Play offered no indication that the launcher had opened a wireless controller. Controller prompts could disappear without a deliberate change of input.
- **Cause:** The shell tracked only the first controller, displayed hints only after a recognized action and hid them on any pointer notification. Navigation tests injected actions after discovery.
- **Resolution:** Track connected controllers independently of the most recent input. Show the active device name on hover and restore prompts on connection, entry to Play or controller input. Ignore stationary pointer notifications.
- **Prevention:** Exercise connection, pointer jitter, mouse takeover, directional input and disconnection. The device indicator must survive a switch to mouse input while prompts follow the input mode.
