# FR-0081: A Steam launch handoff was reported as refused

- **Status:** fixed
- **Severity:** p1
- **Area:** game/rimworld
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook-games/games/rimworld/tests/Re.Eco.RimWorld.Tests/RimWorldWorkspaceTests.cs
- **Source:** `rook-games/games/rimworld/src/Re.Eco.RimWorld/RimWorldWorkspace.cs`; `rook-modules/libs/Re.Steam/SteamClient.cs`

## Symptom

`rl rimworld play --steam --allow-launch` asked Steam to start a Steam-owned RimWorld install,
but reported `Launched: false` and surfaced an error even when Steam accepted the handoff. The
false refusal affected Linux Steam installs, where there is no native RimWorld executable and the
Steam handoff is the only launch path; Windows users who explicitly selected `--steam` were affected
too.

## Cause

The workspace tested `result.Started && result.ExitCode is 0`. A Steam handoff deliberately does
not wait for the game or the client front process, so its result has `ExitCode == null` and
`AwaitingSteam == true`. The check treated "no exit code" as failure. The same method also created
a fresh `SteamClient` instead of using the client injected by the module, so a test or a platform
adapter could not observe or replace the request.

## Resolution

The workspace keeps the injected `SteamClient` and uses it for the handoff. Acceptance now uses
`SteamCommandResult.AwaitingSteam`, the shared handoff contract. The argument-free launch request
uses Valve's documented `steam://run/<appid>` URL; explicit game arguments keep the client's
argument front end.

## Prevention

`RimWorldWorkspaceTests.SteamLaunchTreatsAHandoffAsStartedAndUsesTheInjectedClient` supplies a fake
Steam environment and a recording runner that returns `ExitCode: null`. It requires `Launched` to
be true, requires no error, and asserts the exact `steam://run/294100` request. A regression to
exit-code acceptance or to a second unobservable client fails before the product surface can report
a successful handoff as refused.
