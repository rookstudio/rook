# FR-0210: Navigating or updating an operation rebuilt unrelated screens
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/OverviewAndNavigationHeadlessTests.cs
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/ThreadingHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/ViewModels/ShellWindowViewModel.cs`; `rook/apps/desktop/Rook.Desktop.App/Views/MainWindow.Layout.cs`
- **Symptom:** A tab switch could stall the desktop. An unrelated notification could replace a focused game card.
- **Cause:** Every route property triggered a synchronous pass over all screens. A blanket change notification then reapplied window resources and layout even when appearance had not changed.
- **Resolution:** Coalesce feed notifications, flush pending changes at the end of UI commands, and update only the affected screen lists. Refresh the layout after the new route and workspace agree.
- **Prevention:** Keep keyboard focus on a game action during an unrelated notification and exercise background state, operation progress and prompts together on the UI dispatcher.
