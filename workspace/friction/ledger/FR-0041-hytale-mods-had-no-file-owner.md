# FR-0041: Hytale mod files had no ownership record
- **Status:** fixed · **Severity:** p1 · **Area:** game/content · **Found:** 2026-12-11 · **Fixed:** 2026-12-11
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/Catalog/HytaleContentDeploymentTests.cs
- **Source:** `rook-games/games/hytale/src/Re.Eco.Hytale/Catalog/HytaleModsService.cs`
- **Symptom:** Hytale installed catalog mods with `AtomicFileSet` and a metadata lock, then renamed and deleted managed files directly for enable, disable and remove.
- **Cause:** The Hytale ecosystem owned both intent (catalog id, enabled state, dependencies) and file effects, but had no durable file-ownership record.
- **Resolution:** `HytaleContentDeployment` wraps one engine per instance. `HytaleModsService` downloads and validates the batch, then applies the complete managed desired set through the engine; the content lock is written only after the engine commits.
- **Prevention:** The Hytale adapter tests exercise install, ownership inspection, managed remove, purge with local files, package adoption, fail-closed intent and instance removal. No Hytale command writes a managed mod file outside the engine; local files remain untracked and survive purge.
