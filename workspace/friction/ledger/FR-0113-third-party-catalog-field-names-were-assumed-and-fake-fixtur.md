# FR-0113: Third-party catalog field names were assumed and fake fixtures cannot catch schema drift

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/content
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-games/games/terraria/tests/Re.Eco.Terraria.Tests/TerrariaModCatalogTests.cs
- **Guard:** test: rook-games/games/terraria/tests/Re.Eco.Terraria.Tests/Fixtures/tmlapis-1.4-betterzoom.json
- **Source:** `rook-games/games/terraria/src/Re.Eco.Terraria/TerrariaModCatalog.cs`; `rook-games/games/terraria/tests/Re.Eco.Terraria.Tests/Fixtures/tmlapis-1.4-betterzoom.json`

## Symptom

Terraria read the public tModLoader mirror's `versions[].mod_version` as the mod version and
`versions[].tmodloader_version` as the loader build. The mirror means the opposite: it maps
tModLoader's `versionsummary` `{tModLoaderVersion}:{modVersion}` onto those names in that order.
Every hand-written fixture used the adapter's own labels, so the suite passed while real searches
compared the Terraria assembly version with a loader build and filtered out every mod that had
version metadata.

## Cause

A mirrored catalog is an external contract with field names that may not mean what they say, and a
fixture written from the adapter's assumptions proves only that the adapter is self-consistent. No
recorded real response was checked in, so a label inversion could not fail a test.

## Resolution

The recorded `/1.4/mod` response is checked in as
`Fixtures/tmlapis-1.4-betterzoom.json`, and `TerrariaModCatalogTests` asserts that the mirror's
`mod_version` holds the tModLoader build while `tmodloader_version` holds the mod version. The
adapter maps the real field meanings (mod `5.3.0`, loader `2026.6.3.4`) and compatibility uses the
right pair.

## Prevention

`TheRecordedMirrorSchemaMapsModAndLoaderVersionsToTheRealFields` in
`TerrariaModCatalogTests.cs` reads the recorded fixture copied to the test output and fails if the
field mapping or compatibility check inverts again. Other games that mirror a third-party API
should follow the same pattern: check in a recorded live payload and assert the mapped meaning
rather than synthesizing a fixture from the adapter's own assumptions.
