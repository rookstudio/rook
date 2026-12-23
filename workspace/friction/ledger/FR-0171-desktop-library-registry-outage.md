# FR-0171: A registry outage hid installed games in the desktop library
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-21 · **Fixed:** 2026-12-21
- **Guard:** test: rook/apps/desktop/Rook.Desktop.Core.Tests/Library/LibraryViewModelTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.Core/Library/LibraryViewModel.cs`
- **Symptom:** The library could not show local game cards when the signed catalog was unavailable. The failure was especially visible when opening the launcher directly into the library.
- **Cause:** Overview, installed modules and registry pages shared one failure path. The local view depended on finishing the remote offer list.
- **Resolution:** Keep local game cards and their installed module details on a typed registry-unavailable response. Discard incomplete offer pages and stale metadata. Discover shows the catalog failure and offers a retry; other query failures keep their original handling.
- **Prevention:** The library tests exercise first-page refusal, recovery, a later-page refusal after a successful refresh, and a second recovery. They check that local games remain visible without stale update offers.
