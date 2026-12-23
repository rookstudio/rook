# FR-0104: An external store install cannot compose with a launcher-owned backup set
- **Status:** fixed · **Severity:** p2 · **Area:** game/drg · **Found:** 2026-12-13 · **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Cli.Tests/BackupTests.cs
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/src/Re.Cli.App/BackupPlanBuilder.cs`, `rook-games/games/drg/modules/Re.Module.Drg/DrgGameStatus.cs`, `rook/src/Re.Module.Contracts/Product/BackupContracts.cs`
- **Symptom:** DRG is store-owned for its install (Steam) and launcher-owned for its mod profiles, library and integration pak. The backup surface can describe only the launcher-owned part.
- **Cause:** `BackupPlanBuilder` consults `IExternalStoreGame` only inside the `status is not IBackupGame` branch (`rook/src/Re.Cli.App/BackupPlanBuilder.cs:89`).
- **Resolution:** `BackupPlanBuilder` now evaluates a game that implements both `IBackupGame` and `IExternalStoreGame`: it builds the launcher-owned entries and records the external-store roots as an explicit omission instead of dropping the interface.
- **Prevention:** `BackupTests` exercises a game that is both backup-owned and store-owned, asserting the launcher sets and the omission count are both present; `rook/gate.sh` runs the suite.
