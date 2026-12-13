# FR-0121: Pack feed activation is restart-scoped

- **Status:** accepted
- **Severity:** p2
- **Area:** module/content
- **Found:** 2026-12-13
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipePackFeedTests.cs
- **Source:** `rook-modules/modules/Re.Module.Recipes/RecipePackFeed.cs`; `rook-modules/modules/Re.Module.Recipes/RecipesModule.cs`

## Symptom

`rl recipe packs update` and `rollback` write the new generation pointer, but the running launcher
keeps the pack cards and commands it composed at module load. The command reports
`RestartRequired=yes`; a person who does not restart sees the old packs until the next process.

## Cause

The recipes module registers one provider, share adapters and dynamic commands at composition
time. Pack cards, command declarations and effectful check results are derived from the catalog
that was loaded then. The platform has no live module-generation swap for a provider's data
catalog, and rebuilding the provider in place would create two identities for the same pack in one
process.

## Decision

Activation is restart-scoped. The state pointer and immutable generation are durable, so the next
start loads exactly the selected signed generation; check/update/rollback all return
`RestartRequired` when the pointer changes. The accepted cost is that a running process cannot show
new pack versions or remove a retired pack without a restart.

Exit condition: a live catalog swap that replaces one provider generation atomically, removes the
old cards and commands, and keeps the same pack identity without a duplicate registration.
