# FR-0097: Diagnostics cannot read supervised session output

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/diagnostics
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Application.Tests/Launching/LaunchSessionOutputStoreTests.cs
- **Guard:** test: rook/tests/Re.Application.Tests/Launching/LaunchWorkflowTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleCapabilityTests.cs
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

## Resolution

The diagnostics contract now has `DiagnosticSourceKinds.SessionOutput`, `LaunchSessionOutput` and
`ILaunchSessionOutputs.LatestAsync`. The platform's `LaunchSessionOutputStore` records bounded
combined stdout/stderr (256 KiB) plus metadata under the runtime `launch-outputs` directory using
hash-derived file names, atomic temp-file publication, user-only permissions and tolerant latest
lookup that skips corrupt records. `LaunchWorkflow` records every supervised session through that
store and `Program` registers the store for modules. `HytaleDiagnosticGame` takes an optional
`ILaunchSessionOutputs`, declares a `launch-output` source when the log file exists, and emits a
`hytale.launch.failed` error finding with the exit code/error and output tail; a missing log file
still reports the recorded exit metadata without claiming a readable path.

## Prevention

`LaunchSessionOutputStoreTests` covers latest filtering, traversal-safe names, corrupt-record
tolerance and atomic/permission behavior; `LaunchWorkflowTests` covers supervised output recording;
`HytaleCapabilityTests` covers the declared session-output source, failed-exit finding,
missing-file metadata finding and null-output fallback.
