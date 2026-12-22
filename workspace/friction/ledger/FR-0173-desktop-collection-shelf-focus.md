# FR-0173: Editing another collection reset the current library page

- **Status:** fixed
- **Severity:** p2
- **Area:** launcher/desktop
- **Found:** 2026-12-22
- **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/LibraryDiscoverHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/ViewModels/LibraryScreenViewModel.Shelf.cs`

## Symptom

Changing a collection from the second page of recently played games returned the player to the first page. Keyboard focus was lost even when the same cards were still in the library.

## Cause

A membership change rebuilt the visible rows even when it only affected a count in the sidebar.

## Resolution

Refresh collection counts in place. Rebuild the shelf only when the collection being edited is the one being viewed.

## Prevention

A headless test checks that the focused card survives a membership edit and that removing a game from the open collection still removes it from view.
