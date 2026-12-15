# FR-0116: A Steam library card and a recipe card for the same app have no shared merge key

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/presentation
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.Module.Library.Tests/LibrarySnapshotTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Library.Tests/LibraryModuleTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Steam.Tests/SteamModuleTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/PlatformStatusCommandTests.cs
- **Source:** `rook-modules/modules/Re.Module.Recipes/RecipeRuntime.cs`; `rook-modules/modules/Re.Module.Recipes/RecipeCommands.cs`

## Symptom

When a Steam app is also covered by a recipe pack, the Library/Steam home surfaces show two cards:
the Steam library card keyed by the app id and the recipe card keyed by `eco:<pack.Id>`. Both now
publish the same `steamAppId` fact, but no surface collapses them, so the user sees a duplicate
entry and the two cards can disagree about install and profile state.

## Cause

A recipe's platform identity is `eco:<pack.Id>` while a Steam card is identified by its app id.
Facts carry `steamAppId` after the instance work, but the presentation/Library contract has no
declared merge key or precedence, so the overlay cannot know the two cards describe one install.
Classifying a recipe card by `source`/`kind` distinguishes it from a Steam card but does not join
the two.

## Resolution

The card contract now has `GameExternalIdentity` (provider-owned `Re.Steam.SteamIdentity.AppKind`),
`GameCardSources` (`module`, `recipe`, `local`, `store`) with explicit rank, and `OwningStore`,
`Source`, `Kind` and `ExternalIdentity` on `GameStatus`/`LauncherGameView` and Library rows. Steam
cards and recipe cards publish the Steam app identity; the Library catalog and the CLI status
projection collapse healthy cards sharing an external identity, choosing the winner by source rank
with deterministic source/game-id tie-breakers. The losing card becomes an alias that resolves to
the winner, its user overlay fields merge under the winner with preserved precedence, overlay writes
through an alias go to the canonical winner, and losing snapshots are deleted so a provider outage
cannot resurrect the duplicate. Legacy name-based dedupe remains for cards without an identity.

## Prevention

`LibrarySnapshotTests` covers identity merge precedence, alias snapshot deletion and legacy cards
without identity; `LibraryModuleTests` covers alias organize/write migration and overlay
precedence; `SteamModuleTests` asserts the Steam card publishes its source, owning store and Steam
app identity; `PlatformStatusCommandTests` locks identity-based card merging by source precedence
and deterministic tie-breaking.
