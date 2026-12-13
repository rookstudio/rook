# FR-0113: Third-party catalog field names were assumed and fake fixtures cannot catch schema drift

- **Status:** open
- **Severity:** p1
- **Area:** sdk/content
- **Found:** 2026-12-13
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

## Next

Keep the recorded `/1.4/mod` response under the game's tests and assert the mapped meaning, as
Terraria now does. For any other game that mirrors a third-party API, record a live response and
fail on an unknown shape instead of silently treating it as absent metadata. A platform-level
fixture convention (recorded payload plus schema assertion) would make this a shared guard rather
than a per-game habit.
