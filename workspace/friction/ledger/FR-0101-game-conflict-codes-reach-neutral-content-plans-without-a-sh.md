# FR-0101: Game conflict codes reach neutral content plans without a shared kind mapper or validation

- **Status:** fixed
- **Severity:** p2
- **Area:** game/rimworld
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleConformanceTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftCapabilityTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleContentEditTests.cs
- **Guard:** test: rook-games/games/rimworld/tests/Re.Module.RimWorld.Tests/RimWorldContentTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeCapabilitiesTests.cs
- **Source:** `rook-games/games/rimworld/modules/Re.Module.RimWorld/RimWorldContentGame.cs`; `rook/src/Re.Module.Contracts/Product/ContentContracts.cs`; `rook-games/games/drg/modules/Re.Module.Drg/DrgContentGame.cs`

## Symptom

`ContentConflict.Kind` is an unvalidated string. RimWorld publishes `missing-dependency`,
`missing-reference`, `duplicate-package-id`, `cycle` and `incompatible`; DRG publishes `missing`
and its own resolution tokens. Before this slice's mapping, a GUI grouping on the documented
`ContentSortConflictKinds` tokens silently dropped every RimWorld finding. Even with a mapping in
one game there is no shared rule, so the next game repeats the mistake.

## Cause

The content and sort contracts document a small kind vocabulary but define no mapper, no validation
and no conformance assertion. Each game passes its own diagnostic code through, and the neutral
surface has no way to reject an unknown token or require the documented one.

## Resolution

`ContentConflictKindMap` is the shared validated mapper: it rejects empty game codes, duplicate
keys and targets that are not `ContentSortConflictKinds.IsKnown`, and can create a
`ContentConflict` directly. `ContentSortConflictKinds` gained `Missing`, `Incompatible`, `Other`
and `IsKnown`, and `IContentConflictKindSource` publishes an adapter's map. Module conformance now
requires every `IContentGame` contribution to publish a non-null map, reporting
`content.conflict-kind-map-missing` otherwise. RimWorld moved its mapping to
`RimWorldConflictKinds` covering every RimWorld diagnostic code (with an `Other` fallback), and
Minecraft, Hytale, DRG, Terraria, Sunrise and Recipes publish validated maps and map emitted game
codes to neutral tokens instead of passing raw codes through.

## Prevention

`ModuleConformanceTests` locks the missing-map issue; `MinecraftCapabilityTests`,
`HytaleContentEditTests`, `RimWorldContentTests` and `RecipeCapabilitiesTests` assert every code
each adapter emits maps to a known neutral kind, with RimWorld additionally asserting every
diagnostic code and the status-published map.
