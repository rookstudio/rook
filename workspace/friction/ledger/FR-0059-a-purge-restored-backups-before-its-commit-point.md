# FR-0059: A purge restored backups before its commit point
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/recovery · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.GameKit.Tests/DeploymentCrashHarnessTests.cs
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentDeploymentJournalSecurityTests.cs
- **Commit:** rook@718e988
- **Source:** `src/Re.GameKit/ContentDeployment/ContentDeploymentEngine.cs`
- **Symptom:** A purge moved a previously recorded backup back to its target before deleting the ownership record. A crash after that restore left both the purge's undo copy and the restored target at the same path.
- **Cause:** The purge treated restoration as part of the journaled effects, but the restore itself was never journaled. Rollback could not tell a restored backup from a foreign file the user had placed at the same path, so it failed closed forever.
- **Resolution:** The purge records every restorable backup in its manifest, commits by deleting the ownership record, closes the journal, and only then restores the backups.
- **Prevention:** The crash matrix now includes `purge-restored-backup` at `purge-record-before-close`: the harness creates a user edit, lets the next apply record it as a backup, then kills the purge at the old fault point.
