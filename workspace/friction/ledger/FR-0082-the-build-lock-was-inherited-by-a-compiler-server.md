# FR-0082: The workspace build lock was inherited by a compiler server
- **Status:** fixed · **Severity:** p1 · **Area:** tooling/build · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** check: rook/workspace/build-lock-test.sh
- **Commit:** rook@b8c840a
- **Source:** `rook/workspace/with-build-lock.sh`
- **Symptom:** After a `dotnet test` finished, the workspace build lock stayed held. Other gates and direct tests waited indefinitely even though no build was running.
- **Cause:** `with-build-lock.sh` ended with `exec ... flock "$lock" "$@"`. `flock` opened the lock descriptor and then executed the command with that descriptor still open.
- **Resolution:** The wrapper now takes the lock in its own shell and closes descriptor 9 for the child:
- **Prevention:** `rook/workspace/build-lock-test.sh` runs a locked command that leaves a background child, then requires a non-blocking `flock` to acquire the same lock immediately. With the old `exec flock` form the background child keeps the descriptor and the check fails.
