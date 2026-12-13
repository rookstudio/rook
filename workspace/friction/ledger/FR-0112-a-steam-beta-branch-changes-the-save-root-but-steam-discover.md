# FR-0112: A Steam beta branch changes the save root but Steam discovery hides BetaKey

- **Status:** open
- **Severity:** p1
- **Area:** sdk/steam
- **Found:** 2026-12-13
- **Source:** `rook/src/Re.Steam/SteamEnvironment.cs`; `rook/src/Re.Steam/SteamModels.cs`; `rook-games/games/terraria/src/Re.Eco.Terraria/TerrariaLayout.cs`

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

## Next

Expose the selected branch from `SteamApp` (a `Branch`/`BetaKey` member read from
`UserConfig.BetaKey`), test it against an `.acf` that names a branch, and let Terraria resolve
`tModLoader-preview`/`tModLoader-1.4.3` from it. Until then the module claims only the stable save
root and does not write to a branch it cannot verify.
