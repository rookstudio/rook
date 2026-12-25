# FR-0209: A new instance can start from an archive
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/GameWorkspaceChangesHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/ViewModels/WorkspaceActions.cs`; `rook/apps/desktop/Rook.Desktop.App/Views/InstanceShelf.axaml.cs`
- **Symptom:** A player with a pack and no instances could only start from a blank instance in the workspace.
- **Cause:** Creation fields could describe options but not a local file chosen for one specific game and operation.
- **Resolution:** Games advertise archive extensions and download requirements. The desktop binds a local selection to that game's create request without adding an archive format to the shell or granting access to later actions.
- **Prevention:** Exercise import from a global-only shelf, reject stale games, relative paths and unadvertised extensions, and verify that the accepted selection creates one instance request without a technical review in standard mode.
