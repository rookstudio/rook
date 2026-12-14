# FR-0146: Persisted pack cache trust was authoritative

- **Status:** fixed
- **Severity:** p1
- **Area:** module/content
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/GameCatalogTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/modules/Re.Module.Recipes/PackCatalog.cs`

## Symptom

A tampered local pack cache could present forged trust flags or digests as admitted packs, and a
legacy `packs-<mvid>.reg.json` cache could bypass recomputation from the signed index.

## Cause

The catalog persisted verification results and loaded them as trusted state instead of treating
the cache as an untrusted copy of raw documents. Legacy registration-only cache files were still
accepted.

## Resolution

The persisted pack cache is removed. Every load reads the signed embedded pack resources, parses
and validates them against the signed embedded index and the registered vocabulary, and deletes
any legacy `packs-<mvid>.json` or `packs-<mvid>.reg.json` files in place. No mutable registration
or document cache is read or written, so a forged cache cannot supply trust, digests or metadata.

## Prevention

`GameCatalogTests` seeds tampered cache bodies, forged unindexed packs and legacy cache files, and
asserts they are discarded while the catalog loads only the signed embedded resources;
`RecipePackFeedTests` verifies feed checks discard a tampered cache; `rook-modules/gate.sh` runs
the suite.
