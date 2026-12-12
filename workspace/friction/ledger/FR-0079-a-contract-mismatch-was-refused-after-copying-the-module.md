# FR-0079: A contract mismatch was refused only after copying the module

- **Status:** fixed
- **Severity:** p1
- **Area:** module/loader
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleAbiTests.cs
- **Source:** `rook/src/Re.Modules/LauncherModuleLoader.cs`; `ModuleAbi.cs`

## Symptom

A contract-3 source build with the normal user module root took 40 seconds to several minutes before
answering any command. The root held twelve contract-2 modules, each about 500 MB because a portable
package carried native runtime assets for every platform. The command eventually printed one
`MODULE_ABI_MISMATCH` per module and worked; a clean root was instant.

## Cause

The loader verified trust, copied every module into a private snapshot, and only then read the entry
assembly's `Re.Module.Contracts` reference. Every old module paid a full snapshot copy before the
cheap PE check that rejected it. The copy uses `WriteThrough`, so the cost was worse than a normal
file copy.

## Resolution

The loader reads the entry PE reference and its dependency references on the source directory before
`SnapshotModule`. The snapshot is still verified and inspected again after copying; the early check
is a fast rejection, not the security boundary. The twelve-module root now answers `rl status` in
481 ms with the same diagnostics.

## Prevention

`Loader_RefusesAnOldAbiBeforeSnapshottingTheModule` places a symlinked directory in an old-ABI module
(which would make snapshotting fail) and requires the ABI diagnostic, not a snapshot error. The
template checks also keep the loadable path exercised end to end. The devkit still recommends a
clean `RL_MODULES` root for source work, but only to keep the output quiet, not to avoid a stall.
