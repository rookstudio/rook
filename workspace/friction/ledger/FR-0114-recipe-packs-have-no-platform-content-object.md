# FR-0114: Recipe packs have no platform content object

- **Status:** open
- **Severity:** p1
- **Area:** module/content
- **Found:** 2026-12-13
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

## Next

Introduce a pack-aware content contract or an adapter that publishes the `install` instance's
profile as a platform content target, then route apply/update/enable/disable through it. Until
that seam exists, document the private command surface as the limitation (G18) rather than
pretending the platform content UI covers packs.
