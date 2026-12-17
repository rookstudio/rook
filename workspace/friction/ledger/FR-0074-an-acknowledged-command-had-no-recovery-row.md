# FR-0074: An acknowledged command had no recovery row

- **Status:** fixed
- **Severity:** p2
- **Area:** tooling/daemon
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@0ac3bdf
- **Guard:** test: rook/tests/Re.Daemon.Tests/Server/RecoveryTests.cs
- **Source:** `src/Re.Application/Api/OperationCoordinator.cs`; `src/Re.LauncherHost/OperationStoreHostPlugin.cs`; `src/Re.Application/Operations/StoreOperationStore.cs`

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

`RecoveryTests::Typed_inflight_rows_are_sealed_recovery_required_with_kernel_recovery_summary` seeds
an in-flight store row, starts the typed server, and requires the operation summary, outcome, terminal
event and store row to report `RecoveryRequired` with kernel/module diagnostics.
`Non_cooperative_inflight_operation_is_left_for_next_start_recovery` proves a shutdown that cannot
finish keeps the pending row for the next start instead of reviving it.
