# FR-0081: A Steam launch handoff was reported as refused
- **Status:** fixed · **Severity:** p1 · **Area:** game/rimworld · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook-games/games/rimworld/tests/Re.Eco.RimWorld.Tests/RimWorldWorkspaceTests.cs
- **Source:** `rook-games/games/rimworld/src/Re.Eco.RimWorld/RimWorldWorkspace.cs`; `rook-modules/libs/Re.Steam/SteamClient.cs`
- **Symptom:** `rl rimworld play --steam --allow-launch` asked Steam to start a Steam-owned RimWorld install, but reported `Launched: false` and surfaced an error even when Steam accepted the handoff.
- **Cause:** The workspace tested `result.Started && result.ExitCode is 0`. A Steam handoff deliberately does not wait for the game or the client front process, so its result has `ExitCode == null` and `AwaitingSteam == true`.
- **Resolution:** The workspace keeps the injected `SteamClient` and uses it for the handoff. Acceptance now uses `SteamCommandResult.AwaitingSteam`, the shared handoff contract.
- **Prevention:** `RimWorldWorkspaceTests.SteamLaunchTreatsAHandoffAsStartedAndUsesTheInjectedClient` supplies a fake Steam environment and a recording runner that returns `ExitCode: null`. It requires `Launched` to be true, requires no error, and asserts the exact `steam://run/294100` request.
