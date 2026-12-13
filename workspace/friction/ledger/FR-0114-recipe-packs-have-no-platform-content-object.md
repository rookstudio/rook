# FR-0114: Recipe packs have no platform content object

- **Status:** fixed
- **Severity:** p1
- **Area:** module/content
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeContentTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipePackageServiceTests.cs
- **Source:** `rook-modules/modules/Re.Module.Recipes/RecipeCommands.cs`; `rook/src/Re.Module.Contracts/Product/ContentContracts.cs`; `rook/src/Re.Module.Contracts/Product/ContentUpdateContracts.cs`

## Symptom

A game pack exposes its installed set, update check, enable/disable and profile apply only through
`rl recipe mods ...`. The platform content surface enumerates `IContentUpdate`/`IContentGame`
objects, and a pack contributes none, so the Library/Steam content UI shows no content for a pack
and no generic apply path can reach it. The game-specific command tree is therefore the only mod
lifecycle, and platform content features silently do not exist for 316 packs.

## Cause

The recipes runtime was added as a status/data contribution: one `RecipeGameStatus` per pack
implements `IGameStatus`, `IDiagnostics` and `IGameVerify` (a separate `IShareGame` carries profile
sharing), but the content contract was designed around a compiled game adapter object. A pack is
generated data with no compiled adapter to implement `IContentUpdate`/`IContentGame`, and the
contract does not address a data pack or its `install` instance.

## Resolution

`RecipeGameStatus` now implements `IContentGame`, `IContentEdit`, `IContentApply` and
`IContentUpdate` over the active profile. The adapter publishes stable
`thunderstore:Namespace/Name` entries, resolves exact closures through the shared
`ThunderstoreResolver`, applies through the same journaled profile writer as the commands, and
keeps `IBackupGame`/`ICaptureSource` on the same card. `rl content ...` and `rl updates ...` reach
every pack without a pack-specific command tree; the private `rl recipe ...` surface remains for
loader, profile and pack operations that the platform does not model.

## Prevention

`RecipeContentTests` covers profile listing, search, dependency resolution, loader-requirement
refusal, consented apply, enable/disable, update with a new required dependency, backup and
capture roots. `RecipePackageServiceTests` keeps the exact resolver and journaled apply path
covered, so a future capability cannot silently fall back to the private commands.
