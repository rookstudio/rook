# FR-0190: Retrying a registry read disconnected the library
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/ErrorAndConnectionHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.App/ViewModels/ShellWindowViewModel.cs`; `rook/apps/desktop/Rook.Desktop.Discover/DiscoverView.axaml`
- **Symptom:** Retrying an unavailable registry in Discover temporarily removed module destinations and set the library count to zero.
- **Cause:** Discover offered two retry controls. The suggested action always reconnected the daemon, clearing the shared snapshot, while the other button refreshed the active route.
- **Resolution:** Expose the suggested action once and route catalog and registry retries to the active read. Keep connection recovery separate. Do not display a count for a missing result set.
- **Prevention:** Hold a retry in flight, check that local games and module destinations remain available, then exercise both another registry refusal and recovery.
