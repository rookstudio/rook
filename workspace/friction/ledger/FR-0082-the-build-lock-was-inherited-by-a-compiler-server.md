# FR-0082: The workspace build lock was inherited by a compiler server

- **Status:** fixed
- **Severity:** p1
- **Area:** tooling/build
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** check: rook/workspace/build-lock-test.sh
- **Commit:** rook@416396b
- **Source:** `rook/workspace/with-build-lock.sh`

## Symptom

After a `dotnet test` finished, the workspace build lock stayed held. Other gates and direct tests
waited indefinitely even though no build was running. `fuser` showed a lingering `VBCSCompiler`
holding the lock file.

## Cause

`with-build-lock.sh` ended with `exec ... flock "$lock" "$@"`. `flock` opened the lock descriptor
and then executed the command with that descriptor still open. The compiler server is deliberately
long-lived and inherited the descriptor, so it kept the lock after the command and its parent had
exited. Killing the compiler server released the lock, and the same cycle repeated on the next
build.

## Resolution

The wrapper now takes the lock in its own shell and closes descriptor 9 for the child:

```bash
exec 9>"$lock"
flock -x 9
ROOK_BUILD_LOCK_HELD=1 "$@" 9>&-
```

The shell holds the lock for exactly the command's lifetime; the compiler server and any other
descendant inherit no lock descriptor. A nested gate still sees `ROOK_BUILD_LOCK_HELD=1` and does
not try to take the lock again.

## Prevention

`rook/workspace/build-lock-test.sh` runs a locked command that leaves a background child, then
requires a non-blocking `flock` to acquire the same lock immediately. With the old `exec flock`
form the background child keeps the descriptor and the check fails. `verify.sh` runs this guard on
every workspace verification.
