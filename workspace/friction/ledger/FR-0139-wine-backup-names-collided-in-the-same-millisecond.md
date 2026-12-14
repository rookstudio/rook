# FR-0139: Wine backup names collided in the same millisecond

- **Status:** fixed
- **Severity:** p2
- **Area:** module/wine
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.GameFamilies.Loaders.Tests/WineDllOverridesTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/libs/Re.GameFamilies.Loaders/WineDllOverrides.cs`

## Symptom

A clean modules gate failed in `EnsureAddsTheOverrideAndRemoveRestoresTheOriginalRegistry` with
`IOException: The file '.../user.reg.rook-backup-20261214162944160' already exists`. The same test
passed on slower runs.

## Cause

`WineDllOverrides.Backup` named backups from `DateTime.UtcNow` with millisecond precision and
called `File.Copy(..., overwrite: false)`. `Ensure` and the immediately following `Remove` each
write a receipt backup; on a fast host both landed in the same millisecond, so the second copy
collided with the first. The collision was a real operation failure, not only a test artifact,
because a caller can perform adjacent Wine mutations in one process.

## Resolution

Backup names now append a per-operation GUID suffix after the timestamp, keeping every operation's
backup distinct while preserving the timestamp ordering and the existing `user.reg.rook-backup-*`
glob. The regression test exercises `Ensure` followed immediately by `Remove` and still runs
against the real Wine prefix in CI.

## Prevention

`WineDllOverridesTests.EnsureAddsTheOverrideAndRemoveRestoresTheOriginalRegistry` asserts the
backup and receipt survive the two adjacent mutations; `gate.sh` runs the suite with
`RL_REQUIRE_WINE=1` in CI so it cannot be skipped silently.
