# FR-0060: A cross-volume deployment move was not crash-atomic

- **Status:** fixed
- **Severity:** p1
- **Area:** game/content
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@718e988
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentDeploymentJournalSecurityTests.cs
- **Source:** `src/Re.GameKit/ContentDeployment/ContentDeploymentExecutor.cs`

## Symptom

When the deployment state directory and a game root lived on different volumes, `File.Move`
failed and the backup/undo path fell back to `File.Copy`. A kill during the copy left a partial
undo file while the target still existed; recovery's conflict check then treated the run as
unrecoverable. A power loss after the copy was recorded but before it was durable could restore
garbage over the user's file.

## Cause

The fallback copied directly to the published undo path and trusted the destination's existence as
proof that the move completed. It also lacked the write-through flush that the link copy path
already uses.

## Resolution

The fallback copies to a sibling partial file, flushes it through the filesystem, renames it to the
undo path, and only then deletes the source. Rollback recognises a target and undo copy with
identical bytes as a completed copy and drops the duplicate instead of failing.

## Prevention

`UndoKeepsAnIdenticalTargetAndDropsTheDuplicateUndoCopy` constructs the crash window directly: the
same bytes exist at both paths and recovery must keep the target. The crash matrix also runs the
real purge and apply paths with the copy method.
