# FR-0178: Changing shelves briefly replaced available covers with landscapes
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/LibraryDiscoverHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.Sdk/GameArtwork.cs`
- **Symptom:** Changing a Play collection or library layout flashed the missing-art landscape on games with readable covers.
- **Cause:** Each recycled tile discarded its bitmap and treated the next pending decode as missing artwork. Checks waited for all covers to finish loading.
- **Resolution:** Share pending and decoded images by window, image revision and size. Keep a bounded set of idle covers and paint landscapes only for absent or failed sources.
- **Prevention:** Rebind to another game, replace the control, then return to the same artwork without pumping the dispatcher. A warm cover must already be visible; a different game must never inherit it.
