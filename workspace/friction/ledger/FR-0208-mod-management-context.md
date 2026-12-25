# FR-0208: Installed entries lost their management context
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/GameWorkspaceFilterHeadlessTests.cs
- **Source:** `rook/src/Re.Module.Contracts/Product/ContentContracts.cs`; `rook/apps/desktop/Rook.Desktop.App/ViewModels/GameWorkspaceScreenViewModel.Content.cs`
- **Symptom:** A managed dependency looked like a normal toggle, a filtered list hid which entries needed it, and the picker kept the old enabled count after a bulk edit.
- **Cause:** The row projection discarded dependency edges, providers had no neutral classification and the target feed ignored content edits.
- **Resolution:** Providers classify entries and catalog results, describe order semantics and enforce edits. The desktop projects both dependency directions before filtering and refreshes target summaries on content changes.
- **Prevention:** Filter a mixed profile down to the parent or dependency, check the hidden relationship in each direction and verify that managed entries remain read-only. `GameWorkspaceViewModelTests.Workspace_catalog_epoch_and_domain_invalidation_reload_sections_and_preserve_selection` checks the refreshed selection and target after an edit.
