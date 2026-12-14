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

Cache schema 2 stores only the raw pack documents; every load recomputes trust from the signed
embedded index and the actual bytes, discarding and rebuilding forged or legacy caches. The
mutable registration-only cache path is removed.

## Prevention

`GameCatalogTests` corrupts persisted trust/digest fields, legacy caches and malformed documents
and asserts the rebuilt catalog stays unadmitted until signatures and digests pass;
`rook-modules/gate.sh` runs the suite.
