# FR-0100: The neutral sort contract cannot express tiers, forced edges or incompatibilities and has no registration seam
- **Status:** fixed · **Severity:** p2 · **Area:** game/rimworld · **Found:** 2026-12-13 · **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentSortPlannerTests.cs
- **Guard:** test: rook-games/games/rimworld/tests/Re.Module.RimWorld.Tests/RimWorldSortProviderTests.cs
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleConformanceTests.cs
- **Source:** `rook-games/games/rimworld/src/Re.Eco.RimWorld/RimWorldSorter.cs`; `rook/src/Re.Module.Contracts/Product/ContentSortContracts.cs`; `rook/src/Re.Module.Contracts/ModuleContracts.cs`
- **Symptom:** RimWorld keeps a 432-line private sorter even though the platform publishes `IContentSortProvider`. The contract cannot express the tier vocabulary RimWorld and RimSort actually use…
- **Cause:** The neutral entry/plan vocabulary was designed for LOOT-style masters and after/before edges only, and the registration surface was never added.
- **Resolution:** The neutral sort contract now carries the ordering facts game sorters use: `ContentSortEntry` gained `Tier`, `ForceAfter`, `ForceBefore`, `IncompatibleWith` and `Framework`, and `ContentSortConflictKinds` gained `Missing`, `Incompatible`, `Other` with `IsKnown`.
- **Prevention:** `ContentSortPlannerTests` locks tier ordering, forced edges, incompatibility deduplication and the complete cycle order; `RimWorldSortProviderTests` asserts the provider matches the sorter across pins, tiers, dependencies, references, cycles and ties…
