# FR-0184: Installed packages need a separate desktop execution decision
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/DesktopModuleReviewTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/ViewModels/DesktopViewSession.cs`; `rook/docs/adr/0013-desktop-session-trust.md`
- **Symptom:** A separately built module could not supply a native page without editing the trusted build roster.
- **Cause:** A valid package signature identifies bytes but cannot authorize running them in a user's window. Approving only the main assembly would leave its private dependencies outside review.
- **Resolution:** Keep ordinary surfaces available. Offer a separate session-only action for eligible installed views and compare the complete reviewed file set with a fresh host decision before activation.
- **Prevention:** DesktopModuleReviewTests changes a dependency after review, exercises the accepted signed-file projection with a real companion, and opens a new shell to verify that approval did not persist.
