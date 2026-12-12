# FR-0074: An acknowledged command had no recovery row

- **Status:** fixed
- **Severity:** p2
- **Area:** tooling/daemon
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@0ac3bdf
- **Guard:** test: rook/tests/Re.Application.Tests/DaemonCommandTests.cs
- **Source:** `src/Re.Application/Operations/CommandSessionHost.cs`; `DaemonRecovery.cs`; `OperationLedger.cs`

## Symptom

A command started with `wait:false` was acknowledged, but no ledger row existed. After a daemon
crash, `ops list` omitted it and `attach` was not-found, unlike kernel submits. The client had an
ack for work the daemon could not account for.

## Cause

Command sessions used their own history store and never wrote the operation ledger that crash
recovery reads.

## Resolution

A started command writes a command-kind ledger row before it runs and deletes it on a terminal
result. Recovery routes command rows into the command host as `RecoveryRequired`; terminal history
wins over a stale row. The public constructors and ledger API stay unchanged; the new ledger shape
is internal and defaults old rows to kernel work.

## Prevention

`DaemonCommandTests` starts a real long-running command against `StoreOperationLedger`, disposes the
host without a terminal, and requires a fresh recovery to find it as `RecoveryRequired` in the
command host. A completed command stays `Succeeded` and is not revived.
