# FR-0070: A registry fetch replaced the last known-good cache

- **Status:** fixed
- **Severity:** p2
- **Area:** module/registry
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@0ac3bdf
- **Guard:** test: rook/tests/Re.Cli.Tests/ModuleRegistryCacheTests.cs
- **Source:** `src/Re.Modules/Management/ModuleRegistryLoader.cs`

## Symptom

`ReadDocumentAsync` wrote a fetched registry or index to the cache as soon as the HTTP body
arrived. Signature and parse verification happened later. A proxy error page, a truncated body, or
a document signed by the wrong key destroyed the previously verified offline fallback.

A child registry whose fresh cache predated a signed index digest was also skipped instead of
refetched, so a valid registry update could fail until the cache TTL expired.

## Cause

The cache file was treated as transport state rather than as the last verified admission decision.
The child mismatch path had no refetch step.

## Resolution

A fetched document carries a deferred commit. The caller invokes it only after `LoadRegistryJson`
or `ModuleRegistryIndex.Load` accepts the document; a rejected fetch leaves the previous cache
byte-identical. A child digest mismatch triggers exactly one `refresh: true` fetch and re-checks
the signed digest before use.

## Prevention

`ModuleRegistryCacheTests` runs the real parser and signature verifier over a scripted HTTP
handler: an invalid fetch leaves the last good cache untouched, a mismatch refetches once and uses
the matching document, and a truncated body creates no cache file.
