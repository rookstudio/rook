# FR-0030: Single-install games had no stable content instance id

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/content
- **Found:** 2026-12-10
- **Fixed:** 2026-12-10
- **Guard:** test: rook-games/games/rimworld/tests/Re.Module.RimWorld.Tests/RimWorldContentTests.cs
- **Guard:** test: rook-games/games/terraria/tests/Re.Module.Terraria.Tests/TerrariaContentTests.cs
- **Source:** `rook-games/games/rimworld` and `rook-games/games/terraria` content adapters

## Symptom

`rl content list|search|plan|install` requires an instance id because a game version and loader
must never be guessed. RimWorld and Terraria own one install and no platform instance list, so
their first content adapters had no id to publish. Each game would have invented a token, and the
platform would have carried an undocumented convention.

## Cause

`ContentProfile.InstanceId` named the game-owned profile but the contract offered no shared id for
the one-install case. Only multi-instance games and games with named profiles had a clear answer.

## Next

Define one stable token for a game with a single content profile, and make the platform docs say
when a game uses its own profile id instead.

## Resolution

`ContentInstanceIds.Single` is `install`. RimWorld and Terraria publish it as their one profile id;
DRG keeps its profile names and Minecraft/Hytale keep their platform instance ids. The platform
still requires `--instance`, so a single-install game never makes the resolver guess.

## Prevention

The RimWorld and Terraria content tests assert the published profile id and the refusal for any
other id. A game that invents a second convention fails its own module tests before the platform
command sees it.
