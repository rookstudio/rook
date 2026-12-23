# FR-0088: Two processes could create instances with the same name
- **Status:** fixed · **Severity:** p1 · **Area:** game/hytale · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleStateTests.cs
- **Source:** `rook-games/games/hytale/src/Re.Eco.Hytale/HytaleState.cs`
- **Symptom:** Two launcher processes adding different instance ids with the same display name, or with the same game directory, could both pass the duplicate scan and both be written.
- **Cause:** No store primitive enforces a unique value across entities. The name and game-directory checks lived in `AddInstanceAsync` before the per-row `TryAddAsync`; two processes could read the same empty set, then insert different rows.
- **Resolution:** Schema 3 adds normalized name and game-directory maps to the small `hytale.state/index` row. Add, rename and remove reserve or release keys through one atomic index update.
- **Prevention:** `HytaleStateTests.ConcurrentAddsWithTheSameNameCannotBothSucceed` starts two states over one `YieldingStore`, submits the same name under different ids, and requires exactly one success, one name conflict and one surviving row.
