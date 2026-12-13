# FR-0127: Library cached a snapshot while the game registry changed underneath it

- **Status:** fixed
- **Severity:** p2
- **Area:** module/library
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook-modules/tests/Re.Module.Library.Tests/LibraryCatalogCacheTests.cs
- **Source:** `rook-modules/modules/Re.Module.Library/LibraryCatalog.cs`

## Symptom

A game or game-status provider added after a library read stayed invisible for up to the catalog's
one-second TTL. The registry had changed, but `ListAsync(refresh:false)` kept returning the old
snapshot because only the overlay generation participated in cache validity.

## Cause

The cache key was `(timestamp, overlay version, entries)`. `IGameStatusRegistry.Revision` was not
part of it, and the overlay generation does not move when a module contributes a card.

## Resolution

The cache now stores `(timestamp, overlay version, registry revision, entries)` and captures both
versions before building. A revision change invalidates the snapshot immediately; the TTL remains
for provider contents that change without a revision bump, and a host without a registry keeps the
old cached behavior.

## Prevention

`LibraryCatalogCacheTests` adds a static game and a provider after the first read and asserts both
appear on the next non-refresh read, while an unchanged revision still reuses the cached instance.
