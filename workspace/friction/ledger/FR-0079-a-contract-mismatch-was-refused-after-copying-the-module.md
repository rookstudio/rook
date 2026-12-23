# FR-0079: A contract mismatch was refused only after copying the module
- **Status:** fixed · **Severity:** p1 · **Area:** module/loader · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleAbiTests.cs
- **Source:** `rook/src/Re.Modules/LauncherModuleLoader.cs`; `ModuleAbi.cs`
- **Symptom:** A contract-3 source build with the normal user module root took 40 seconds to several minutes before answering any command. The root held twelve contract-2 modules, each about 500 MB because a portable package carried native runtime assets…
- **Cause:** The loader verified trust, copied every module into a private snapshot, and only then read the entry assembly's `Re.Module.Contracts` reference. Every old module paid a full snapshot copy before the cheap PE check that rejected it.
- **Resolution:** The loader reads the entry PE reference and its dependency references on the source directory before `SnapshotModule`. The snapshot is still verified and inspected again after copying; the early check is a fast rejection, not the security boundary.
- **Prevention:** `Loader_RefusesAnOldAbiBeforeSnapshottingTheModule` places a symlinked directory in an old-ABI module (which would make snapshotting fail) and requires the ABI diagnostic, not a snapshot error. The template checks also keep the loadable path exercised end to end.
