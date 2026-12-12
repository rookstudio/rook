# FR-0088: Two processes could create instances with the same name

- **Status:** fixed
- **Severity:** p1
- **Area:** game/hytale
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleStateTests.cs
- **Source:** `rook-games/games/hytale/src/Re.Eco.Hytale/HytaleState.cs`

## Symptom

Two launcher processes adding different instance ids with the same display name, or with the same
game directory, could both pass the duplicate scan and both be written. The entity-per-instance
state split made each instance row independent, but uniqueness was still checked against an earlier
`ReadAsync` snapshot before the row insert.

## Cause

No store primitive enforces a unique value across entities. The name and game-directory checks lived
in `AddInstanceAsync` before the per-row `TryAddAsync`; two processes could read the same empty set,
then insert different rows. Renames had the same check-then-write gap.

## Resolution

Schema 3 adds normalized name and game-directory maps to the small `hytale.state/index` row. Add,
rename and remove reserve or release keys through one atomic index update. A conflicting add throws
`HytaleInstanceNameConflictException` and deletes the row it just inserted; a conflicting rename
restores the previous name in its row. A schema-2 index is migrated in place by rebuilding the maps
from the existing instance rows. The maps use a case-insensitive comparer for names and an ordinal
comparer for game directories.

## Prevention

`HytaleStateTests.ConcurrentAddsWithTheSameNameCannotBothSucceed` starts two states over one
`YieldingStore`, submits the same name under different ids, and requires exactly one success, one
name conflict and one surviving row. `MigratesAStoredIndexToTheUniquenessMaps` proves the schema-2
upgrade populates both maps. The Hytale gate packages and runs the full module suite.
