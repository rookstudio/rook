# FR-0102: Shared profiles carry opaque game JSON with no normalized content references or install hints

- **Status:** open
- **Severity:** p2
- **Area:** game/rimworld
- **Found:** 2026-12-13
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

## Next

Add optional normalized content references (provider id, version, digest, install hint) or a
resolver callback to the sharing contract, then make RimWorld's payload v2 while keeping v1
readable. A conformance check should require either normalized refs or an explicit accepted
game-owned payload with a documented gap.
