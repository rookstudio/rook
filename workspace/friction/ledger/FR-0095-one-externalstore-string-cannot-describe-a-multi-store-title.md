# FR-0095: One ExternalStore string cannot describe a multi-store title

- **Status:** open
- **Severity:** p2
- **Area:** game/hoyo
- **Found:** 2026-12-13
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

## Next

Replace or augment the single token with a set of stores and make the install/status result carry
the store that actually owns this copy; migrate status, update and backup consumers. Then HoYo can
declare HoYoPlay plus Steam truthfully instead of choosing one.
