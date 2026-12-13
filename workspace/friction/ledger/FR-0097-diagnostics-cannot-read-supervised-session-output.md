# FR-0097: Diagnostics cannot read supervised session output

- **Status:** open
- **Severity:** p1
- **Area:** sdk/diagnostics
- **Found:** 2026-12-13
- **Source:** `rook-games/games/hytale/modules/Re.Module.Hytale/HytaleDiagnosticGame.cs`, `rook-games/games/hytale/src/Re.Eco.Hytale/HytaleLaunch.cs`, `rook/src/Re.Module.Contracts/Product/DiagnosticContracts.cs`

## Symptom

A native client can die before it flushes its own game log, and `rl hytale doctor` then reports
only the stale log tail. The supervised launch's stdout/stderr and exit code hold the early crash
and the non-zero exit, but `IDiagnostics` can only declare `DiagnosticSource` paths the game
module knows. Hytale's own launch goes through the kernel's `IProcessStarter`, whose captured output
and journal are not exposed to the game module, so `HytaleDiagnosticGame` declares only
`UserData/Logs`, crash reports and JVM fatal logs.

## Cause

`DiagnosticSource` carries a required `Path`; there is no session-output source kind and no
platform way for a game to name the output of the launch the platform supervised. `IProcessSession`
already exposes `OutputPath` and `ReadOutputAsync` for module-owned processes, but the approved
game-launch path owns its output in the kernel and never hands that path to the game contribution.
Every native game therefore loses the earliest crash evidence and the exit code.

## Next

Add a session-output diagnostic source (or a platform-owned per-session log path a game can
declare) to the diagnostics contract, and have the launch supervisor publish the output path and
exit code to the same contribution. Then Hytale can list the supervised output beside the game log.
