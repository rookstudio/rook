# FR-0102: Shared profiles carry opaque game JSON with no normalized content references or install hints

- **Status:** fixed
- **Severity:** p2
- **Area:** game/rimworld
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Sharing.Tests/ShareTests.cs
- **Guard:** test: rook/tests/Re.Sharing.Tests/ShareAdapterBoundaryTests.cs
- **Guard:** test: rook-games/games/rimworld/tests/Re.Module.RimWorld.Tests/RimWorldShareTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleShareGameTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeShareTests.cs
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleConformanceTests.cs
- **Source:** `rook-games/games/rimworld/modules/Re.Module.RimWorld/RimWorldShareGame.cs`; `rook/src/Re.Module.Contracts/Product/SharingContracts.cs`; `rook/src/Re.Module.Contracts/Product/ContentContracts.cs`

## Symptom

A shared RimWorld load order is a `rimworld/loadorder-v1` JSON blob of profile name, game version
and package ids. The receiver can only warn about missing mods; it has no Workshop id, source or
install hint, so it cannot offer the one-command install RimSort gets from a
PackageId→PublishedFileId database. Hytale and Terraria have the same opaque-payload shape.

## Cause

`ShareGamePayload` has no normalized content references and no resolver callback. Each game invents
a schema, and the platform cannot deduplicate, preview or resolve content across games even when the
game already has the data.

## Resolution

The sharing contract now carries `ShareContentEntry.InstallHint`, optional normalized
`ShareGamePayload.References`, `SharePayloadContract` (`Normalized` or `GameOwned(gap)`) and
`IShareGamePayloadContract`. `ShareManager` refuses an adapter without a declared contract or a
game-owned payload without an accepted gap, and module conformance requires registered share
adapters to implement the contract. `ShareCodec` validates references (bounds, unique printable
ids, digests, sizes and single-line bounded install hints) and round-trips them canonically.
RimWorld captures `rimworld/loadorder-v2` with mod name, version, source and Workshop id in both
the payload and normalized references/install hints, while v1 load orders remain readable for
preview and apply; Hytale, Terraria and Recipes declare their payload contracts, and game-owned
adapters such as Minecraft and SS14 state the accepted gap.

## Prevention

`ShareTests` locks reference round-trip, canonical ordering/revision and malformed-reference
refusals; `ShareAdapterBoundaryTests` locks the missing-contract refusal; `RimWorldShareTests`
covers v2 round-trip, v1 compatibility, install hints and malformed v2 refusal;
`HytaleShareGameTests` and `RecipeShareTests` cover their adapters; `ModuleConformanceTests` locks
the conformance issue for a share adapter without a payload contract.
