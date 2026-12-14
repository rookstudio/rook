# FR-0110: Playtime is copied into game payloads instead of projected

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/presentation
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Application.Tests/Product/GameStatusPlayProjectionTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytalePlayProjectionTests.cs
- **Guard:** test: rook/tests/Re.Application.Tests/Product/GameTargetRegistryTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/PlatformStatusCommandTests.cs
- **Source:** `rook-games/games/sunrise/src/Re.Eco.Sunrise/SunriseLocalLauncher.cs`; `rook-games/games/hytale/modules/Re.Module.Hytale/HytaleGameStatus.cs`; `rook/src/Re.Module.Contracts/Product/PlayStats.cs`

## Symptom

`IPlayStats` already records Sunrise sessions because `PlayDescriptor` is set, but every instance
row starts at zero. Several games either show stale zeroes or repeat a `GetGameAsync` merge into
their own instance and payload records (Hytale merges per instance; Sunrise now does the same in
`SunriseLocalLauncher`). The durable ledger is not the displayed source.

## Cause

The platform exposes play statistics as a separate read surface. It never projects them into
`GameStatus.Targets`, `LauncherInstanceView` or a game's payload, so a game that wants real
`PlayedSeconds`/`LastPlayed` must know the ledger exists and merge it itself. A game that does not
merge silently displays zero.

## Resolution

`GameStatusPlayProjection` is the platform projection from the durable play ledger onto neutral
activity views: `ReadAllAsync` performs one `ListGamesAsync` call with an empty-dictionary fallback
for a null/broken ledger, `ReadGameAsync` performs one `GetGameAsync` call with a null fallback, and
`Apply` overlays played seconds, last-played time and the live running session onto matching
`LauncherInstanceView.Activity` and `GameTarget.Activity` while preserving other fields. Status and
target surfaces use it: `PlatformStatusCommand`, `GameTargetRegistry` and the Library catalog
project ledger activity once per read; Hytale's status and operations no longer merge stats
themselves, and `SunriseLocalLauncher` dropped its stats parameter and per-instance merge while
Sunrise status/operations project through the shared helper.

## Prevention

`GameStatusPlayProjectionTests` covers one-read behavior, broken-ledger fallback and instance/target
projection; `HytalePlayProjectionTests` asserts Hytale leaves activity to the platform projection
and reads the ledger once per instance list; `GameTargetRegistryTests` and
`PlatformStatusCommandTests` assert published/legacy target activity is projected and a broken
ledger still renders working games.
