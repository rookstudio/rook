# FR-0219: Content changes briefly unloaded the open game and disabled the shell
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/desktop · **Found:** 2026-12-25 · **Fixed:** 2026-12-25
- **Guard:** test: rook/apps/desktop/Rook.Desktop.Core.Tests/GameWorkspace/GameWorkspaceViewModelTests.cs
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/GameWorkspaceChangesHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.Core/State/PagedFeed.cs`; `rook/apps/desktop/Rook.Desktop.App/Views/MainWindow.axaml`
- **Symptom:** Toggling a resource pack replaced the header, selection and tabs with the empty workspace and painted unrelated controls as disabled.
- **Cause:** Same-scope invalidation cleared visible data before the next snapshot arrived. The shell treated direct actions as modal reviews. Tests inspected only the final state.
- **Resolution:** Retain same-scope projections while reloading, guard stale actions, preserve matching mounts and reserve disabled chrome for actual dialogs.
- **Prevention:** Observe every workspace notification during an edit, not just its result. Keep explicit resets and changes of game or epoch separate from refreshes.
