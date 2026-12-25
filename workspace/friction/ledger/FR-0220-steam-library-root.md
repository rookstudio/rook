# FR-0220: Steam discovery passed a linked root to confined game readers
- **Status:** fixed · **Severity:** p1 · **Area:** module/steam · **Found:** 2026-12-25 · **Fixed:** 2026-12-25
- **Guard:** test: rook-modules/tests/Re.Steam.Tests/SteamDiscoveryTests.cs
- **Source:** `rook-modules/libs/Re.Steam/SteamEnvironment.cs`
- **Symptom:** A standard Linux Steam installation appeared in Library but its installed integration was reported unreadable.
- **Cause:** Discovery canonicalized library roots only for deduplication. Installation paths retained the Steam alias, which confined readers correctly rejected.
- **Resolution:** Resolve the library root before constructing app paths. Do not follow links in game content.
- **Prevention:** Assert the installation path returned through a linked Steam root, not just the number of discovered libraries.
