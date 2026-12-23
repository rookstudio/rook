# FR-0175: A toolbar hint disappeared while its target was still hovered
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/PreferencesThemeHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/Views/MainWindow.Hints.cs`
- **Symptom:** Moving directly between buttons flashed the second hint for a frame even though the pointer stayed over the second button.
- **Cause:** The shared presenter could start showing a new hint while the previous hint was still fading to zero opacity.
- **Resolution:** A single timer schedules either a handoff or a dismissal. An exit no longer leaves a completed animation on the shared presenter.
- **Prevention:** Move between two toolbar controls and verify that the second hint remains visible past both animations, then disappears on exit.
