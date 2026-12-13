# FR-0104: An external store install cannot compose with a launcher-owned backup set

- **Status:** open
- **Severity:** p2
- **Area:** game/drg
- **Found:** 2026-12-13
- **Source:** `rook/src/Re.Cli.App/BackupPlanBuilder.cs`, `rook-games/games/drg/modules/Re.Module.Drg/DrgBackupGame.cs`, `rook/src/Re.Module.Contracts/Product/BackupContracts.cs`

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

## Next

Give a backup entry or set an owner (`launcher`, `store:<id>`, `game`) instead of making the
interface mutually exclusive, and let a store-owned game keep its launcher-owned sets while the
build records the store-owned roots it intentionally omits. Add a conformance case for a game that
is both `IBackupGame` and store-owned.
