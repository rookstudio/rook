# FR-0097: Diagnostics cannot read supervised session output
- **Status:** fixed · **Severity:** p1 · **Area:** sdk/diagnostics · **Found:** 2026-12-13 · **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Application.Tests/Launching/LaunchSessionOutputStoreTests.cs
- **Guard:** test: rook/tests/Re.Application.Tests/Launching/LaunchWorkflowTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleCapabilityTests.cs
- **Source:** `rook-games/games/hytale/modules/Re.Module.Hytale/HytaleDiagnosticGame.cs`, `rook-games/games/hytale/src/Re.Eco.Hytale/HytaleLaunch.cs`, `rook/src/Re.Module.Contracts/Product/DiagnosticContracts.cs`
- **Symptom:** A native client can die before it flushes its own game log, and `rl hytale doctor` then reports only the stale log tail. The supervised launch's stdout/stderr and exit code hold the early crash and the non-zero exit…
- **Cause:** `DiagnosticSource` carries a required `Path`; there is no session-output source kind and no platform way for a game to name the output of the launch the platform supervised.
- **Resolution:** The diagnostics contract now has `DiagnosticSourceKinds.SessionOutput`, `LaunchSessionOutput` and `ILaunchSessionOutputs.LatestAsync`. The platform's `LaunchSessionOutputStore` records bounded combined stdout/stderr (256 KiB) plus metadata under the runtime `launch-outputs`…
- **Prevention:** `LaunchSessionOutputStoreTests` covers latest filtering, traversal-safe names, corrupt-record tolerance and atomic/permission behavior; `LaunchWorkflowTests` covers supervised output recording…
