# FR-0095: One ExternalStore string cannot describe a multi-store title

- **Status:** fixed
- **Severity:** p2
- **Area:** game/hoyo
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-games/games/honkai/tests/Re.Module.Honkai.Tests/HonkaiModuleTests.cs
- **Guard:** test: rook-games/games/honkai/tests/Re.Module.Honkai.Tests/HonkaiPlayTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Steam.Tests/SteamModuleTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/PlatformStatusCommandTests.cs
- **Source:** `rook-games/games/hoyo/src/Re.Eco.HoYo/HoYoGameStatus.cs`, `rook/src/Re.Module.Contracts/Product/LauncherContract.cs`

## Symptom

`GameCapabilities.ExternalStore` is one nullable string per game. A HoYo title can be owned by
HoYoPlay, Steam, Epic or a Microsoft Store build at the same time, and the owning store differs per
install. Honkai Impact 3rd already declares `ExternalStore = "hoyoplay"` while a Steam copy of the
same game can be the install discovery finds, so status, ownership, backup and update facts can all
name the wrong client.

## Cause

The contract models store ownership as a per-game token rather than per-install ownership, and it
cannot express a set of possible stores. A game must either pick one and lie about the others or
leave the field empty and lose the fact entirely.

## Resolution

`GameCapabilities.ExternalStores` is now a list of every store that may own a title, and
`IExternalStoreGame.ExternalStores` exposes the same set to backup/status consumers.
`GameStatus.OwningStore` and `LauncherGameView.OwningStore` carry the store that actually owns the
discovered copy (null when the launcher owns it). HoYo computes its set from the descriptor's Steam
app id (`["hoyoplay"]` or `["hoyoplay", "steam"]`) and reports `OwningStore` as `steam` or
`hoyoplay` from the discovered install; Steam, DRG, Hytale, Terraria and RimWorld also publish
their owning store. Status grouping prefers `OwningStore` and falls back to the first declared
`ExternalStores` token, while passive storefront classification requires a declared store and no
launch path.

## Prevention

`HonkaiModuleTests` locks the multi-store declaration (`hoyoplay` plus `steam`) and owning-store
readout; `HonkaiPlayTests` covers a Steam-owned install; `SteamModuleTests` asserts the Steam card's
owning store and external stores; `PlatformStatusCommandTests` locks owning-store grouping
precedence and passive-storefront classification.
