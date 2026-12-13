# FR-0092: Pack updates and rollback have no platform lifecycle

- **Status:** open
- **Severity:** p1
- **Area:** game/minecraft
- **Found:** 2026-12-13
- **Source:** `rook-games/games/minecraft/src/Re.Eco.Minecraft/Packs/PackModels.cs`; `rook-games/games/minecraft/modules/Re.Module.Minecraft/MinecraftContentUpdateGame.cs`; `rook/src/Re.Module.Contracts/Product/ContentUpdateContracts.cs`

## Symptom

A pack-first instance keeps one `PackProvenance` and at most `Pending`/`Active` generation
recipes. Updating a pack records the new generation, but there is no hold/pin, check-only state or
rollback to the previous generation, and only a Modrinth-installed pack records a provider identity
that `pack update` can follow. Local and CurseForge imports are terminal unless the user reimports
the old archive. The same shape recurs in every pack-first game.

## Cause

`IContentUpdate` models item updates (mods), not a pack object with provenance, generations and a
rollback point. The platform has no pack-generation lifecycle contract, so each game invents its own
registry state and cannot offer a uniform pin/check/apply/rollback.

## Next

Add a platform pack-generation seam with pin, check, apply and rollback, or extend `IContentUpdate`
to address a pack object rather than a single item. Migrate `PackModels`, `MinecraftPackRegistry`
and the pack update adapter once the contract exists; do not build a second game-local history.
