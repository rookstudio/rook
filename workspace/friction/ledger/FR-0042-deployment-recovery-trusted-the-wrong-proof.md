# FR-0042: deployment recovery trusted the wrong commit proof

- **Status:** fixed
- **Severity:** p0
- **Area:** game/content
- **Found:** 2026-12-11
- **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.GameKit.Tests/DeploymentCrashHarnessTests.cs
- **Source:** `src/Re.GameKit/ContentDeployment/ContentDeploymentEngine.cs`

## Symptom

Recovery committed an interrupted deployment whenever the journal revision equalled the
lockfile's file-set revision. A retry that relinked a missing or edited target keeps that revision
unchanged, so a crash after the effect but before its `done` marker was classified as committed:
the missing target stayed missing, the undo copy became an orphan, and the run's effects were never
rolled back. Purge had a second window: it closed and deleted its journal before deleting the
ownership record, so a crash there left a stale record naming files that were already removed.

## Cause

The lockfile already carried `OperationId` as the commit proof, but recovery compared only the
revision hash. Purge also used a journal without a target revision and advanced its close marker
before its commit point.

## Next

Use the operation id, not the revision alone, to prove the record was written by this attempt.
Keep the purge journal open until after the ownership record is deleted and give it the empty-set
revision, so recovery can distinguish "effects ran, record still old" from "record already removed".

## Resolution

Recovery now commits only when the revision matches and either the lockfile's `OperationId` equals
the journal's operation id or the record is empty and the journal carries the empty-set revision
(the purge commit point). Committed branches delete their `undo-*` scratch copies. Purge closes and
deletes its journal after deleting the record. A deterministic child harness kills a real process
at `link-before-done`, `backup-before-done`, `effects-before-record`, `record-before-close`,
`close-before-delete`, and both purge commit edges, then restarts recovery.

## Prevention

`DeploymentCrashHarnessTests` runs the real engine in a child process, arms one exact boundary,
SIGKILLs it, and asserts rollback or commit state from the filesystem. The same-revision case is
covered explicitly. The fault hook is internal, has no environment switch, and is reachable only by
`Re.GameKit.CrashHarness`.
