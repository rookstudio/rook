# FR-0092: Pack updates and rollback have no platform lifecycle

- **Status:** fixed
- **Severity:** p1
- **Area:** game/minecraft
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftPackLifecycleTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Eco.Minecraft.Tests/Packs/PackStateMigrationTests.cs
- **Guard:** test: rook/tests/Re.Application.Tests/ContentUpdates/ContentPackWorkflowTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/ContentPackCommandTests.cs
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

## Resolution

The platform now defines `IContentPackLifecycle` with `ContentPackGeneration`, `ContentPackCheck`,
pin/apply/rollback requests and results, and typed `ContentPackErrorCodes` in
`ContentPackContracts.cs`. `ContentPackWorkflow` discovers the capability on a game contribution,
requires confirmation for every mutation, passes the network grant through and normalizes failures;
the CLI exposes `rl content pack list|check|pin|apply|rollback`. Minecraft migrates its durable
desired state to schema 2 with retained generation history, active/previous/pending pointers and a
durable `Pinned` flag (`PackDesiredStateMigration`), and `MinecraftPackLifecycle` implements apply,
check, pin, update and rollback over those generations while preserving user-owned overrides and
materializing through reconciliation/deployment. Local packs remain listable, checkable and
rollbackable without inventing a remote provider; the pack update route delegates to the same
lifecycle.

## Prevention

`MinecraftPackLifecycleTests` exercises pin blocking, apply/rollback history, side-effect-free
local checks, confirmation/consent refusals and preservation of user files;
`PackStateMigrationTests` locks schema-1 migration without inventing history.
`ContentPackWorkflowTests` and `ContentPackCommandTests` cover confirmation, network grants,
adapter refusal codes and CLI payloads.
