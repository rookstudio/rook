# FR-0206: A different instance could display a restore action for the previous one
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/GameWorkspaceChangesHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/ViewModels/WorkspaceActions.cs`; `rook/apps/desktop/Rook.Desktop.App/ViewModels/GameWorkspaceScreenViewModel.cs`
- **Symptom:** Selecting a second instance left a checkpoint of the first instance in its inspector.
- **Cause:** The checkpoint feed covers a whole game. The inspector and restore action only checked the game identity.
- **Resolution:** Match the selected target as well as the game when projecting the list and before offering to restore.
- **Prevention:** Switch instances, attempt to restore the previous row, then switch back and restore the correct checkpoint.
