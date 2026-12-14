# FR-0144: Deployment backups trusted bytes and unanchored paths

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/content
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentDeploymentIntegrityTests.cs
- **Guard:** test: rook/tests/Re.GameKit.Tests/AtomicFileTests.cs
- **Guard:** test: rook/tests/Re.GameKit.Tests/DeliveryTransactionTests.cs
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/src/Re.GameKit/ContentDeployment/ContentDeploymentExecutor.cs`, `rook/src/Re.GameKit/ConfinedFileSet.cs`

## Symptom

A backup recorded only paths, so a modified or replaced backup could be restored as if it were the
displaced original. Deployment placement and deletion used path-based parent walks vulnerable to
symlink swaps, directory renames were not durably flushed, and recovery could not prove backup
integrity before restoring.

## Cause

Backup records lacked per-file size, SHA-256 and link metadata; writes and deletes resolved paths
component-by-component rather than through anchored no-follow directory descriptors; renames did
not fsync their parent directory; Linux behavior was not consistently separated from portable
fallbacks.

## Resolution

Backup entries now record and verify size, SHA-256 and link status before restore. Confined
operations use Linux `openat`/`O_NOFOLLOW` anchored parent descriptors for writes, moves and
deletes, refuse symlinked components, fsync directories after publication and keep the portable
fallback for other platforms. `DeliveryTransaction` and deployment recovery verify the staged
backup before restoring and preserve remaining entries.

## Prevention

`ContentDeploymentIntegrityTests` exercises tampered backups, symlink-swapped parents, recovery and
plan-hash refusal; `AtomicFileTests` and `DeliveryTransactionTests` cover anchored publication and
rollback. `rook/gate.sh` runs the suite.
