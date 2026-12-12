# FR-0041: Hytale mod files had no ownership record

- **Status:** fixed
- **Severity:** p1
- **Area:** game/content
- **Found:** 2026-12-11
- **Fixed:** 2026-12-11
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/Catalog/HytaleContentDeploymentTests.cs
- **Source:** `rook-games/games/hytale/src/Re.Eco.Hytale/Catalog/HytaleModsService.cs`

## Symptom

Hytale installed catalog mods with `AtomicFileSet` and a metadata lock, then renamed and deleted
managed files directly for enable, disable and remove. Nothing distinguished a file the launcher
owned from a file the user placed. A crash during a batch, a stale lock or a direct `remove` could
leave files and metadata disagreeing; the new platform deployment engine had no game using it.

## Cause

The Hytale ecosystem owned both intent (catalog id, enabled state, dependencies) and file effects,
but had no durable file-ownership record. The platform engine existed only as a contract and a
library; no adapter had migrated an existing writer. Registering an adapter alongside `Stage`,
`SetEnabledAsync` and `RemoveAsync` would have created a second owner.

## Next

Make the engine the only file owner for catalog-managed mods: replace `Stage`, route managed
enable/disable/remove through it, make the Hytale content lock intent rather than ownership, and
forget engine state when an instance is removed.

## Resolution

`HytaleContentDeployment` wraps one engine per instance. `HytaleModsService` downloads and validates
the batch, then applies the complete managed desired set through the engine; the content lock is
written only after the engine commits. Managed enable/disable/remove use the same full-set apply.
Observed-download caches are canonicalized by SHA-256, legacy locks are adopted from verified disk
or cache bytes, and a missing/corrupt/newer lock refuses apply instead of becoming an empty desired
set. Instance removal forgets the deployment record before deleting user data. `HytaleGameStatus`
publishes `IContentDeployment`, so CLI discovery and the launch recovery gate reach the adapter.

## Prevention

The Hytale adapter tests exercise install, ownership inspection, managed remove, purge with local
files, package adoption, fail-closed intent and instance removal. No Hytale command writes a
managed mod file outside the engine; local files remain untracked and survive purge.
