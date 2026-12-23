# FR-0117: Library defaults used XDG roots on Windows and macOS
- **Status:** fixed · **Severity:** p1 · **Area:** module/library · **Found:** 2026-12-13 · **Fixed:** 2026-12-13
- **Guard:** test: rook-modules/tests/Re.Module.Library.Tests/LibraryPathsTests.cs
- **Commit:** rook-modules@5c860d5
- **Source:** `rook-modules/modules/Re.Module.Library.Install/LibraryInstaller.cs`
- **Symptom:** The installer and artwork cache resolved their default user roots through `XDG_DATA_HOME` and `XDG_CACHE_HOME` with `~/.local/share` and `~/.cache` fallbacks on every operating system.
- **Cause:** The library runtime had no host-aware path authority. `LibraryInstaller` and `LibraryArtworkCache` each carried a private `Xdg` helper copied from Linux-oriented code…
- **Resolution:** Add `LibraryPaths` in `Re.Module.Library.Runtime` with explicit Linux, Windows and macOS roots. The installer uses `RookData("library")` and `RookCache("installers")`; the artwork cache uses `RookData("library", "artwork")`.
- **Prevention:** The shared `LibraryPaths` type is the only place allowed to derive a default library root; a future consumer using `XDG_DATA_HOME` directly will fail review.
