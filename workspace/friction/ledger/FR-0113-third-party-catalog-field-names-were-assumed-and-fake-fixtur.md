# FR-0113: Third-party catalog field names were assumed and fake fixtures cannot catch schema drift
- **Status:** fixed · **Severity:** p1 · **Area:** sdk/content · **Found:** 2026-12-13 · **Fixed:** 2026-12-14
- **Guard:** test: rook-games/games/terraria/tests/Re.Eco.Terraria.Tests/TerrariaModCatalogTests.cs
- **Guard:** test: rook-games/games/terraria/tests/Re.Eco.Terraria.Tests/Fixtures/tmlapis-1.4-betterzoom.json
- **Source:** `rook-games/games/terraria/src/Re.Eco.Terraria/TerrariaModCatalog.cs`; `rook-games/games/terraria/tests/Re.Eco.Terraria.Tests/Fixtures/tmlapis-1.4-betterzoom.json`
- **Symptom:** Terraria read the public tModLoader mirror's `versions[].mod_version` as the mod version and `versions[].tmodloader_version` as the loader build.
- **Cause:** A mirrored catalog is an external contract with field names that may not mean what they say, and a fixture written from the adapter's assumptions proves only that the adapter is self-consistent.
- **Resolution:** The recorded `/1.4/mod` response is checked in as `Fixtures/tmlapis-1.4-betterzoom.json`, and `TerrariaModCatalogTests` asserts that the mirror's `mod_version` holds the tModLoader build while `tmodloader_version` holds the mod version.
- **Prevention:** `TheRecordedMirrorSchemaMapsModAndLoaderVersionsToTheRealFields` in `TerrariaModCatalogTests.cs` reads the recorded fixture copied to the test output and fails if the field mapping or compatibility check inverts again.
