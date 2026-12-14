# FR-0104: An external store install cannot compose with a launcher-owned backup set

- **Status:** fixed
- **Severity:** p2
- **Area:** game/drg
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Cli.Tests/BackupTests.cs
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/src/Re.Cli.App/BackupPlanBuilder.cs`, `rook-games/games/drg/modules/Re.Module.Drg/DrgGameStatus.cs`, `rook/src/Re.Module.Contracts/Product/BackupContracts.cs`

## Symptom

DRG is store-owned for its install (Steam) and launcher-owned for its mod profiles, library and
integration pak. The backup surface can describe only the launcher-owned part. The Steam install's
game files are neither included nor recorded as an external-store omission, so the archive looks
complete while a whole ownership dimension is invisible. A game that implements `IBackupGame` never
gets the external-store omission row either.

## Cause

`BackupPlanBuilder` consults `IExternalStoreGame` only inside the `status is not IBackupGame` branch
(`rook/src/Re.Cli.App/BackupPlanBuilder.cs:89`). The contract has one owner concept: a contribution
either backs up its own files or is an external-store catalog entry. There is no per-set owner or
per-root store attribution, so "launcher state is mine, the game install is Steam's" cannot be
recorded without dropping one interface.

## Resolution

`BackupPlanBuilder` now evaluates a game that implements both `IBackupGame` and
`IExternalStoreGame`: it builds the launcher-owned entries and records the external-store roots as
an explicit omission instead of dropping the interface. DRG implements `IExternalStoreGame` beside
its launcher backup sets, and the summary reports the omitted external count.

## Prevention

`BackupTests` exercises a game that is both backup-owned and store-owned, asserting the launcher
sets and the omission count are both present; `rook/gate.sh` runs the suite.
