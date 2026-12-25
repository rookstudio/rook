# FR-0227: Games and module tabs popped in after opening the desktop
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/desktop · **Found:** 2026-12-25 · **Fixed:** 2026-12-25
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/CompositionTests.cs
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/LibraryDiscoverHeadlessTests.cs
- **Guard:** test: rook/apps/desktop/Rook.Desktop.App.Headless.Tests/NativeGameTabHeadlessTests.cs
- **Source:** `rook/apps/desktop/Rook.Desktop.Core/Library/LibraryViewModel.cs`; `rook/apps/desktop/Rook.Desktop.App/Composition/ShellLayout.cs`
- **Symptom:** The first library frame lacked installed games and module tabs. Refresh detached artwork and opening an instance editor left its body empty while a private read ran.
- **Cause:** The local overview waited for unrelated discovery reads, visual identity followed transient DTO references and the first editor read only started on attachment.
- **Resolution:** Bind cards and placements together from the local overview, retain matching tiles and let bundled target tabs start a scoped read before selection.
- **Prevention:** Block registry completion during startup, observe visual detachments across metadata changes and check that a prepared read is target-specific and consumed only once.
