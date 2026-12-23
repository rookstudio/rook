# FR-0042: deployment recovery trusted the wrong commit proof
- **Status:** fixed · **Severity:** p0 · **Area:** game/content · **Found:** 2026-12-11 · **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.GameKit.Tests/DeploymentCrashHarnessTests.cs
- **Source:** `src/Re.GameKit/ContentDeployment/ContentDeploymentEngine.cs`
- **Symptom:** Recovery committed an interrupted deployment whenever the journal revision equalled the lockfile's file-set revision. A retry that relinked a missing or edited target keeps that revision unchanged…
- **Cause:** The lockfile already carried `OperationId` as the commit proof, but recovery compared only the revision hash. Purge also used a journal without a target revision and advanced its close marker before its commit point.
- **Resolution:** Recovery now commits only when the revision matches and either the lockfile's `OperationId` equals the journal's operation id or the record is empty and the journal carries the empty-set revision (the purge commit point). Committed branches delete their `undo-*` scratch copies.
- **Prevention:** `DeploymentCrashHarnessTests` runs the real engine in a child process, arms one exact boundary, SIGKILLs it, and asserts rollback or commit state from the filesystem. The same-revision case is covered explicitly.
