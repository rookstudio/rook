# FR-0150: Launch gate was opt-in per game and bypassed by recipes

- **Status:** fixed
- **Severity:** p1
- **Area:** game/launch
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleModuleTests.cs
- **Guard:** test: rook-games/games/terraria/tests/Re.Module.Terraria.Tests/TerrariaModuleTests.cs
- **Guard:** test: rook-games/games/rimworld/tests/Re.Module.RimWorld.Tests/RimWorldModuleGapTests.cs
- **Guard:** test: rook-games/games/ss14/tests/Re.Module.SS14.Tests/SS14ModuleSurfaceTests.cs
- **Guard:** test: rook-games/games/sunrise/tests/Re.Module.Sunrise.Tests/SunriseModuleTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipePlayGateTests.cs
- **Guard:** gate: rook-games/gate.sh
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-games/games/hytale/modules/Re.Module.Hytale/HytaleOperations.cs`, `rook-games/games/terraria/modules/Re.Module.Terraria/TerrariaProductPlugin.cs`, `rook-games/games/rimworld/modules/Re.Module.RimWorld/RimWorldProductPlugin.cs`, `rook-games/games/ss14/modules/Re.Module.SS14/SS14Operations.cs`, `rook-games/games/sunrise/modules/Re.Module.Sunrise/SunriseProductPlugin.cs`, `rook-modules/modules/Re.Module.Recipes/RecipeCommands.cs`

## Symptom

The platform composed `LauncherLaunchGate` in the CLI, but only DRG, the HoYo family and Minecraft
called it before launch. Hytale, Terraria, RimWorld, SS14, Sunrise and the recipes runtime started
processes or Steam handoffs without the deployment-recovery, content-update and mandatory
game-update checks. Terraria's netplay join also called the game launch directly.

## Cause

`LaunchWorkflow` does not own the gate and each module had to inject and call `IGameLaunchGate`
itself. The contract was documented as "every game's play path calls this", but no compile-time or
test guard checked that new or existing modules actually did it, and a `--allow-launch` preview
split made it easy to miss the effectful branch.

## Resolution

Every compiled game's play command and the recipes runtime now take `IGameLaunchGate` from
services and call it only when `--allow-launch` will actually start a process or Steam handoff.
A blocked decision returns a stable `<module>.launch-blocked` failure with the gate's reason and
next command without launching; gate warnings are surfaced when allowed. Terraria's netplay join
uses the same gate.

## Prevention

Each game module has blocked-gate and allowed-gate tests, and `RecipePlayGateTests` covers both a
direct launch and a Steam handoff plus preview behaviour. The game and modules gates run those
suites. A new game module must still wire `IGameLaunchGate`; the launch-gate contract in
`rook/docs/module-sdk.md` requires the call in the play path.
