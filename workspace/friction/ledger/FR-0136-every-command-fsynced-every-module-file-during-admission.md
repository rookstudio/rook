# FR-0136: Every command fsynced every module file during admission
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/startup · **Found:** 2026-12-14 · **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleAbiTests.cs
- **Guard:** test: rook/tests/Re.Modules.Tests/LauncherModuleLoaderTests.cs
- **Source:** `rook/src/Re.Modules/LauncherModuleLoader.cs` (`CopySnapshot`)
- **Symptom:** Every command that composed modules took 2.7-4.4 seconds on a warm machine; tab completion appeared to hang when it fell back to the live CLI. `rl --version` stayed at ~35 ms, so the cost was in module admission, not process start.
- **Cause:** Admission snapshots each module directory into a private temporary tree. The copy opened every file with `FileOptions.WriteThrough` and called `Flush(flushToDisk: true)` per file.
- **Resolution:** `CopySnapshot` now uses `File.Copy`, which takes the runtime's native copy path and does not force durability. The snapshot is still a byte copy, so admission keeps its immutable-bytes guarantee.
- **Prevention:** The ABI test proves a refused module is rejected before its tree is snapshotted, so the fast path cannot regress into copying rejected bytes.
