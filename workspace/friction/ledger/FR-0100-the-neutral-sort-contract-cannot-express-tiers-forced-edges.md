# FR-0100: The neutral sort contract cannot express tiers, forced edges or incompatibilities and has no registration seam

- **Status:** open
- **Severity:** p2
- **Area:** game/rimworld
- **Found:** 2026-12-13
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

## Next

Either extend `ContentSortEntry`/`ContentSortPlan` with tiers, forced edges, incompatibilities and a
conflict-kind vocabulary, or retire the interface. Add `AddContentSortProvider` plus a conformance
check that requires a real provider, then port RimWorld's sorter behind it and assert the same order
in a contract test.
