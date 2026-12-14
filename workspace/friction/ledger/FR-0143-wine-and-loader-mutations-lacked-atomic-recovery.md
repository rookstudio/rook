# FR-0143: Wine and loader mutations lacked atomic recovery

- **Status:** fixed
- **Severity:** p1
- **Area:** module/wine
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/WineDllOverridesTests.cs
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/LoaderInstallerTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/libs/Re.GameFamilies.Loaders/WineDllOverrides.cs`, `rook-modules/libs/Re.GameFamilies.Loaders/LoaderInstaller.cs`

## Symptom

A crash or concurrent launcher process during a Wine registry override or loader install could
leave a partially written `user.reg`, stale staged files or two installers racing the same game
directory. Symlinked user-data paths and malformed receipts were not refused consistently.

## Cause

Wine writes were direct overwrites with no atomic replace or recovery receipt. Loader install and
remove had no cross-process per-game lock, and transaction staging IDs were not unique/durable
across recovery.

## Resolution

Wine `user.reg` writes refuse symlinked paths and directories, stage through an atomic file
replace, write a receipt and backup before mutation, fail closed on a malformed receipt and repair
missing or stale receipts. Loader inspect/install/remove acquire a per-game cross-process lock and
use a unique transaction staging ID that recovery can own safely.

## Prevention

`WineDllOverridesTests` covers atomic restore, symlink refusal, malformed-receipt failure and
recovery with real Wine in the gate; `LoaderInstallerTests` covers concurrent lock ownership and
staging recovery. `rook-modules/gate.sh` runs both with `RL_REQUIRE_WINE=1`.
