# FR-0074: An acknowledged command had no recovery row
- **Status:** fixed · **Severity:** p2 · **Area:** tooling/daemon · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Daemon.Tests/Server/RecoveryTests.cs
- **Commit:** rook@0ac3bdf
- **Source:** `src/Re.Application/Api/OperationCoordinator.cs`; `src/Re.LauncherHost/OperationStoreHostPlugin.cs`; `src/Re.Application/Operations/StoreOperationStore.cs`
- **Symptom:** A command started with `wait:false` was acknowledged, but no ledger row existed. After a daemon crash, `ops list` omitted it and `attach` was not-found, unlike kernel submits.
- **Cause:** Command sessions used their own history store and never wrote the operation ledger that crash recovery reads.
- **Resolution:** A started command writes a command-kind ledger row before it runs and deletes it on a terminal result. Recovery routes command rows into the command host as `RecoveryRequired`; terminal history wins over a stale row.
- **Prevention:** `RecoveryTests::Typed_inflight_rows_are_sealed_recovery_required_with_kernel_recovery_summary` seeds an in-flight store row, starts the typed server, and requires the operation summary, outcome…
