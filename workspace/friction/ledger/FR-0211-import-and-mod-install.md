# FR-0211: An import and mod install competed for the same workspace
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/GameWorkspaceCatalogHeadlessTests.cs
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/OperationsPromptHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/ViewModels/CatalogBatch.cs`; `rook/apps/desktop/Rook.Desktop.App/ViewModels/OperationDockViewModel.cs`
- **Symptom:** A pack import appeared stuck at zero while downloading assets. Installing mods in a different instance during that import failed after recording a desired revision.
- **Cause:** The catalog treated the absence of an open confirmation as permission to start a second install, but the kernel holds an exclusive workspace lease throughout preparation.
- **Resolution:** While the desktop tracks an install or target creation, keep selection editable but prevent another install or archive import. Recheck retained picks after completion. Display unknown progress without a misleading percentage.
- **Prevention:** Try to start a batch during another install, assert no writes and preserved choices, then check one successful submission. Verify the dock switches from unknown to measurable progress on the first update.
