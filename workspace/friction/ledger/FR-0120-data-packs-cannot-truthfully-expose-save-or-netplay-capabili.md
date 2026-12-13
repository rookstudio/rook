# FR-0120: Data packs cannot truthfully expose save or netplay capabilities

- **Status:** accepted
- **Severity:** p2
- **Area:** module/content
- **Found:** 2026-12-13
- **Source:** `rook-modules/modules/Re.Module.Recipes/RecipeContent.cs`; `rook/src/Re.Module.Contracts/Product/SaveContracts.cs`; `rook/src/Re.Module.Contracts/NetplayContracts.cs`

## Symptom

A recipe card now exposes platform content, update, backup and Steam-capture capabilities, but it
does not implement `ISaveGame` or `INetplayGame`. `rl saves` and netplay therefore cannot use a
data pack even when the underlying game has saves or a joinable world.

## Cause

A Thunderstore ecosystem entry names a game, a loader and a community, not a verified save root or
a host endpoint. Neither fact can be derived from the pack schema or the provider. Declaring a
save root would make snapshot/restore write to a guessed directory; declaring a netplay endpoint
would make the tunnel launch a guessed client address. Both are game facts, and inventing them is
forbidden.

## Decision

No `ISaveGame` or `INetplayGame` adapter is registered for a data pack. The absence is visible in
the support matrix and in the platform capability list. The accepted cost is that `rl saves` and
netplay cannot use these packs until a reviewed primitive exists.

Exit condition: a verified save-root primitive and a typed netplay primitive with tested facts for
at least three games, generated from reviewed pack fields. A generic save directory or a port
heuristic is not a valid fallback.
