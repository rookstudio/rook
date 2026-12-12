# FR-0059: A purge restored backups before its commit point

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/recovery
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@718e988
- **Guard:** test: rook/tests/Re.GameKit.Tests/DeploymentCrashHarnessTests.cs
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentDeploymentJournalSecurityTests.cs
- **Source:** `src/Re.GameKit/ContentDeployment/ContentDeploymentEngine.cs`

## Symptom

A purge moved a previously recorded backup back to its target before deleting the ownership
record. A crash after that restore left both the purge's undo copy and the restored target at the
same path. Recovery refused the pair as a conflict, left the journal in place and blocked every
later apply, purge, ingest or forget for that instance.

## Cause

The purge treated restoration as part of the journaled effects, but the restore itself was never
journaled. Rollback could not tell a restored backup from a foreign file the user had placed at
the same path, so it failed closed forever.

## Resolution

The purge records every restorable backup in its manifest, commits by deleting the ownership
record, closes the journal, and only then restores the backups. A crash before the commit point
rolls back the journaled effects and never sees a restored target; a crash after it is recognised
as a committed purge. The manifest keeps a post-commit crash discoverable.

## Prevention

The crash matrix now includes `purge-restored-backup` at `purge-record-before-close`: the harness
creates a user edit, lets the next apply record it as a backup, then kills the purge at the old
fault point. Recovery must roll back to the owned replacement, not throw `JournalInvalid`.
