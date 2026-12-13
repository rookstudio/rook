# FR-0094: ManagesLaunch conflates launching with supervising a handed-off process

- **Status:** open
- **Severity:** p1
- **Area:** game/hoyo
- **Found:** 2026-12-13
- **Source:** `rook-games/games/hoyo/src/Re.Eco.HoYo/HoYoGameStatus.cs`, `rook/src/Re.Module.Contracts/Product/LauncherContract.cs`

## Symptom

A game whose Play command hands the process to an external client still has only one boolean to
describe launch: `ManagesLaunch`. HoYo's Play starts `HYP.exe` or `steam://rungameid/...` and
discards the process, so it cannot report an exit code, a pid or playtime. Declaring `true` would
promise supervision the launcher never performs; declaring `false` makes an overview look as if the
game cannot be launched at all.

## Cause

`GameCapabilities.ManagesLaunch` is documented as "the launcher supervises the game process", but
its only consumer treats it as "this game can launch". There is no capability for "can launch by
hand-off" and no caveat field for "launched but not supervised", so a hand-off cannot be described
truthfully in the shared vocabulary.

## Next

Split the concept (for example `CanLaunch` plus `SupervisesProcess`), or define hand-off semantics
for `ManagesLaunch` with a contract test and a capability caveat. Migrate the overview and launch
surfaces, then let HoYo declare hand-off launch without claiming supervision.
