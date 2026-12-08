# FR-0007: Module state was a JSON file with an in-process lock

- **Status:** fixed
- **Severity:** p0
- **Area:** sdk/state
- **Found:** 2026-12-04
- **Fixed:** 2026-12-04
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleStateTests.cs
- **Guard:** contract: rook-core/contracts.lock.json
- **Commit:** rook-core@77289f4
- **Commit:** rook-games@46013bd
- **Source:** `reports/hytale-integration-2026-12-04.md` §1.5, §4.9

## Symptom

Hytale kept its state in a JSON file guarded by `SemaphoreSlim` and temp/move. That holds inside one
process, but the CLI, daemon and worker processes could each read-modify-write `state.json` and
overwrite each other. Sunrise, another game module, had a copy of the same pattern.

## Cause

The SDK had no durable store with atomic update and cross-process concurrency, so every game module
invented one.

## Resolution

`IStoreAtomic` adds insert-if-absent and read-modify-write to the kernel store; the SQLite store
implements it. Hytale and Sunrise keep their typed state on that contract, with a fail-closed
legacy import.

## Prevention

`HytaleStateTests` exercises the store surface the module actually uses; the atomic store is a
locked ABI, so a weaker implementation fails the contract gate.
