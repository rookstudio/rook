# FR-0218: Installing a module could freeze the catalog during refresh
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook/apps/desktop/Rook.Desktop.Core.Tests/State/PagedFeedTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.Core/State/PagedFeed.cs`
- **Symptom:** A generation change while installing a module left the desktop stuck loading registry offers.
- **Cause:** Canceling the old page under its lock could invoke a view-model observer inline while the UI held the view-model lock and waited for the page.
- **Resolution:** Retire the page and detach the token source under the lock. Cancel and dispose it outside the lock, after the new state is visible.
- **Prevention:** Invalidate a populated feed during a refresh and observe it synchronously from cancellation. No retired items may be visible and the replacement page must win.
