# FR-0086: A Hytale mirror request dropped its configured headers
- **Status:** fixed · **Severity:** p1 · **Area:** game/hytale · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleMirrorTests.cs
- **Commit:** rook-games@6187e04
- **Source:** `rook-games/games/hytale/src/Re.Eco.Hytale/HytaleMirrorResolver.cs`
- **Symptom:** A mirror descriptor can declare `Headers` for authenticated mirrors. Resolution and download used them, but version discovery, manifest discovery, HTML/JSON index reads and checksum reads called `HttpClient.GetAsync` directly.
- **Cause:** The resolver grew several discovery modes over time. Each added another direct GET, and the header dictionary was already parsed for the build result but was not threaded through the discovery and checksum helpers.
- **Resolution:** Commit `6187e04` routes every mirror GET through one `GetAsync` helper that applies the descriptor headers with `TryAddWithoutValidation`. Headers now cover pattern discovery, manifest, HTML/JSON index, checksum and JSON-index listing paths.
- **Prevention:** `HytaleMirrorTests.SendsMirrorHeadersToVersionDiscovery` uses a recording handler and requires the configured header on the discovery request, not just on the returned build. The full Hytale test project passes 202 tests.
