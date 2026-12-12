# FR-0056: An inherited output pipe could pin a process step

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/process
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Kernel.Tests/ProcessSupervisorTests.cs
- **Commit:** rook@7df02de
- **Source:** `src/Re.Kernel/ProcessSupervisor.cs`

## Symptom

A supervised game or hook could spawn a helper that survived the direct child while inheriting its
stdout/stderr. `WaitForExitAsync` returned, but the two tail readers waited for EOF from the
surviving writer, so the operation never returned and its journal intent stayed open.

## Cause

The direct child's exit was treated as proof that every writer of the redirected pipes had closed.
The daemon's own command host already bounds the same drain, but the kernel supervisor awaited the
read tasks unconditionally.

## Resolution

After the direct child exits, both tail readers are awaited with a two-second drain grace. If they
do not complete, their tails are treated as truncated and the faulting tasks are observed while the
process object is disposed; the outcome still reports the real exit code.

## Prevention

`ProcessSupervisorTests.ADescendantHoldingTheOutputPipeDoesNotHangTheOutcome` starts a shell whose
background child holds the pipe for longer than the grace and requires the outcome within five
seconds.
