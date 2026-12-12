# FR-0089: Parallel DRG tests truncated the native repak extraction

- **Status:** fixed
- **Severity:** p2
- **Area:** game/drg
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook-games/games/drg/tests/Re.Eco.Drg.Tests/DrgTestAssembly.cs
- **Commit:** rook-games@73be3a0
- **Source:** `rook-games/games/drg/tests/Re.Eco.Drg.Tests/DrgTestAssembly.cs`

## Symptom

The DRG ecosystem suite sometimes aborted before reporting a single test: `Test host process
crashed`. The same project passed when run alone, and the gate stopped with exit code 1 even though
every printed test result was green. The output directory's `repak_bind.so` was 1,767,413 bytes
while a complete copy was 4,581,136 bytes and the ELF header still named the larger size.

## Cause

`UAssetAPI` extracts its embedded `repak_bind.so.gz` into `AppContext.BaseDirectory` on the first
`PakBuilder` construction, using `FileMode.Create` with no cross-process lock. xUnit ran several
test collections in parallel; two first-use paths could truncate or read the same output file. A
crashed host left the partial file behind, so the next run loaded the truncated native library and
crashed again. The suite's own assertions never saw the failure because the test host died before
publishing results.

## Resolution

Commit `73be3a0` disables test-collection parallelization for `Re.Eco.Drg.Tests`. The native
bootstrap now has one owner, and a fresh clean build writes the full 4,581,136-byte library. The
suite passes 94 tests in the isolated gate and the full games gate is green.

## Prevention

The assembly-level `CollectionBehavior(DisableTestParallelization = true)` is the guard. A future
attempt to re-enable parallel collections will reintroduce the first-use race; the test suite is
small enough that serial execution is the safe default. The production path remains unchanged:
UAssetAPI still extracts on first use, but the launcher does not construct two `PakBuilder`s
concurrently from separate processes in one output directory.
