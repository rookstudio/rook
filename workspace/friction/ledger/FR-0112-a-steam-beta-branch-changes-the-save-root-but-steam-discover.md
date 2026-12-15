# FR-0112: A Steam beta branch changes the save root but Steam discovery hides BetaKey

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/steam
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-modules/tests/Re.Steam.Tests/SteamDiscoveryTests.cs
- **Guard:** test: rook-games/games/terraria/tests/Re.Eco.Terraria.Tests/TerrariaLayoutTests.cs
- **Guard:** gate: rook-games/gate.sh
- **Source:** `rook-modules/libs/Re.Steam/SteamEnvironment.cs`; `rook-modules/libs/Re.Steam/SteamModels.cs`; `rook-games/games/terraria/src/Re.Eco.Terraria/TerrariaLayout.cs`

## Symptom

tModLoader derives its save folder from the installed branch: stable uses `Terraria/tModLoader`,
preview uses `Terraria/tModLoader-preview`, the 1.4.3 legacy branch uses
`Terraria/tModLoader-1.4.3`, and the old 1.3 branch used `Terraria/ModLoader`. Rook always resolves
the stable folder, so a preview or legacy player lists, edits, backs up and snapshots the wrong
`enabled.json`, worlds and players while every command appears to succeed.

## Cause

Steam records the selected beta branch in the app manifest as `UserConfig.BetaKey`, but discovery
exposes only the install directory and build id. A game that needs a branch-dependent path has no
platform-read source for it, so every module would parse the manifest again itself.

## Resolution

`SteamApp.BetaKey` exposes `UserConfig.BetaKey` parsed from app manifests. `TerrariaLayout` maps
the stable `tModLoader` branch, preview `tModLoader-preview`, 1.4.3 `tModLoader-1.4.3` and 1.3
`ModLoader` to their save roots and refuses unknown branches rather than reading the wrong files.

## Prevention

`SteamDiscoveryTests` covers `.acf` branch parsing and `TerrariaLayoutTests` covers every mapped
branch and the unknown-branch refusal; `rook-games/gate.sh` runs both suites.
