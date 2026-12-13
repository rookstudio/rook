# FR-0126: Steam commands and cards had two independent library clocks

- **Status:** fixed
- **Severity:** p1
- **Area:** module/steam
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook-modules/tests/Re.Module.Steam.Tests/SteamLiveCatalogTests.cs
- **Source:** `rook-modules/modules/Re.Module.Steam/SteamModule.cs`; `SteamGameStatusProvider.cs`

## Symptom

A Steam app installed while the launcher was running appeared on the home-screen card list within
five seconds but stayed absent from `rl steam list` and `rl steam status` until the module reloaded.
The card read and the command surface disagreed about the same local library.

## Cause

`SteamModule.Register` built one immutable `SteamCatalog` for commands and doctor, while
`SteamGameStatusProvider` re-discovered the Steam root on its own five-second TTL and built a
second catalog for cards.

## Resolution

One `SteamCatalogSource` now owns discovery, the TTL and the last good snapshot. `SteamCatalog`,
commands, cards and doctor read that same source; a refresh updates every surface together. A
failed refresh keeps the last good snapshot instead of throwing from a read.

## Prevention

`SteamLiveCatalogTests` installs an app after start, proves pre-TTL reads reuse the snapshot,
advances the clock, and asserts the registry, `steam list` and `steam status` all see the new app.
It also proves provider and commands share one discovery per refresh and survive a throwing
discovery.
