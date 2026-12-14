# FR-0100: The neutral sort contract cannot express tiers, forced edges or incompatibilities and has no registration seam

- **Status:** fixed
- **Severity:** p2
- **Area:** game/rimworld
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentSortPlannerTests.cs
- **Guard:** test: rook-games/games/rimworld/tests/Re.Module.RimWorld.Tests/RimWorldSortProviderTests.cs
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleConformanceTests.cs
- **Source:** `rook-games/games/rimworld/src/Re.Eco.RimWorld/RimWorldSorter.cs`; `rook/src/Re.Module.Contracts/Product/ContentSortContracts.cs`; `rook/src/Re.Module.Contracts/ModuleContracts.cs`

## Symptom

RimWorld keeps a 432-line private sorter even though the platform publishes `IContentSortProvider`.
The contract cannot express the tier vocabulary RimWorld and RimSort actually use: `loadTop`,
`loadBottom`, framework promotion, forced edges and incompatibilities. `ContentSortEntry` carries
only masters/after/before, `IModuleBuilder` exposes no `AddContentSortProvider`, so the public
`ContentSortPlanner` is unreachable from a module. Minecraft's pack order and DRG's unexposed order
have the same shape: every game with real ordering keeps its own sorter and no neutral plan exists.

## Cause

The neutral entry/plan vocabulary was designed for LOOT-style masters and after/before edges only,
and the registration surface was never added. A game cannot opt into the contract without losing
the facts that decide its order, so the private sorter remains the only lossless implementation.

## Resolution

The neutral sort contract now carries the ordering facts game sorters use: `ContentSortEntry`
gained `Tier`, `ForceAfter`, `ForceBefore`, `IncompatibleWith` and `Framework`, and
`ContentSortConflictKinds` gained `Missing`, `Incompatible`, `Other` with `IsKnown`. The planner
orders ready entries by tier then input index, treats missing forced references and incompatible
pairs as blocking typed conflicts, warns on missing soft after/before references, and still returns
a complete deterministic order after a cycle. `ContentSortProviderRegistry`,
`IModuleBuilder.AddContentSortProvider`, module contribution application and conformance now form
the registration seam, and conformance requires a provider whenever `IContentEdit.Edits.Sort` is
true. RimWorld builds neutral entries from its `modDependencies`, load rules, tiers and
incompatibilities, plans them with `ContentSortPlanner`, and exposes the result through
`RimWorldSortProvider`; `RimWorldSorter` uses the same planner for its write path.

## Prevention

`ContentSortPlannerTests` locks tier ordering, forced edges, incompatibility deduplication and the
complete cycle order; `RimWorldSortProviderTests` asserts the provider matches the sorter across
pins, tiers, dependencies, references, cycles and ties; `ModuleConformanceTests` locks duplicate
provider refusal and the missing-provider conformance issue.
