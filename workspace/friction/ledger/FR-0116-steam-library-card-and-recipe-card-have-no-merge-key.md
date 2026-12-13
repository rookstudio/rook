# FR-0116: A Steam library card and a recipe card for the same app have no shared merge key

- **Status:** open
- **Severity:** p2
- **Area:** sdk/presentation
- **Found:** 2026-12-13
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

## Next

Add a shared external-identity/merge key to the card or Library contract (for example
`steamAppId` with an explicit precedence and source order) and make the Library overlay
deduplicate cards that share it. Until the contract exists, keep both cards visible and document
the duplication instead of guessing a join in the UI.
