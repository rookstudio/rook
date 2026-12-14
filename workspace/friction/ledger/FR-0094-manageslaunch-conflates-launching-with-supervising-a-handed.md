# FR-0094: ManagesLaunch conflates launching with supervising a handed-off process

- **Status:** fixed
- **Severity:** p1
- **Area:** game/hoyo
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-games/games/genshin/tests/Re.Module.Genshin.Tests/GenshinModuleTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleModuleTests.cs
- **Guard:** test: rook-games/games/minecraft/tests/Re.Module.Minecraft.Tests/MinecraftCapabilityTests.cs
- **Guard:** test: rook/tests/Re.Application.Tests/Product/GameTargetRegistryTests.cs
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

## Resolution

`GameCapabilities` now separates the two facts: `CanLaunch` says the game exposes a launch path
(supervised or hand-off), and `SupervisesProcess` says the launcher waits for the process and
records its pid/exit. Launch surfaces and `GameTargetRegistry` gate `Launch` on `CanLaunch`. HoYo
declares `CanLaunch = true` with `SupervisesProcess = false`; the Steam/Steam-handoff games (DRG,
Steam-only cards) do the same, while Minecraft, Hytale, RimWorld, SS14 and Sunrise declare
`SupervisesProcess = true`. The legacy `ManagesLaunch` ambiguity is gone, and the HoYo README states
the hand-off caveat.

## Prevention

Game capability tests assert the declaration for both shapes: `GenshinModuleTests` locks
`CanLaunch = true`/`SupervisesProcess = false`, `HytaleModuleTests` locks supervised launch, and
`MinecraftCapabilityTests` locks the launcher-owned supervised case. `GameTargetRegistryTests`
asserts the launch capability follows `CanLaunch`, so a hand-off still offers Play.
