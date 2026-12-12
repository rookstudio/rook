# FR-0055: Recovery ran outside the apply lease

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/recovery
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Kernel.Tests/ApplyLeaseTests.cs
- **Commit:** rook@7df02de
- **Source:** `src/Re.Kernel/KernelSession.cs`; `src/Re.Application/Launching/LaunchWorkflow.cs`; `src/Re.Cli.App/Program.cs`

## Symptom

A launch, `rl kernel recover` or daemon startup could run recovery while another process held the
apply lease. Recovery classifies an unclosed intent with no matching target as a staged orphan and
recursively deletes its staging tree, so it could delete the live writer's staging directory or
close a live process intent with an indeterminate outcome.

## Cause

Only `ReconciliationWorkflow` wrapped recovery, plan and apply in `ApplyLease`. Every other caller
used `KernelSession.RecoverAsync` directly, and that method did not claim the workspace.

## Resolution

Recovery takes the apply lease by default and releases it before a caller starts a process.
Reconciliation, which already holds the lease for its whole span, calls the internal overload with
`leaseHeld: true` instead of acquiring a second handle.

## Prevention

`ApplyLeaseTests.RecoveryRefusesWhileAnApplyLeaseIsHeld` starts a recovery session while a lease is
held and requires the stable `ApplyLeaseBusyException` refusal. No code path can silently discard
another writer's stage.
