# FR-0110: Playtime is copied into game payloads instead of projected

- **Status:** open
- **Severity:** p2
- **Area:** sdk/presentation
- **Found:** 2026-12-13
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

## Next

Project `IPlayStats` into the neutral instance/target views the platform already renders (one read
per status call, with a broken-ledger fallback), or add a required stats read seam that a game
cannot omit. Then remove the per-game merge from `HytaleGameStatus` and `SunriseLocalLauncher`.
