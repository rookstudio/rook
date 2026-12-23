# FR-0098: Capture roots require an instance
- **Status:** fixed · **Severity:** p2 · **Area:** sdk/captures · **Found:** 2026-12-13 · **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Application.Tests/Captures/CaptureWorkflowTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/CaptureCommandTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleCaptureSourceTests.cs
- **Source:** `rook/src/Re.Module.Contracts/Product/CaptureContracts.cs`, `rook-games/games/hytale/modules/Re.Module.Hytale/HytaleCaptureSource.cs`
- **Symptom:** Hytale's F12 screenshots on Windows land in the user-wide `Pictures/Hytale Screenshots` folder, not inside one instance. `CaptureRoot.InstanceId` is a non-null string, so the Hytale adapter has to bind that one global folder to the…
- **Cause:** The capture contract assumes every root belongs to exactly one instance. A platform-global, user-wide media folder has no representation, so a game either fakes an instance id or hides the folder.
- **Resolution:** `CaptureRoot.InstanceId` and `CaptureEntry.InstanceId` are nullable, with null declaring a user-wide/global root; `CaptureInstanceIds.Global` is the explicit filter token and `CaptureList.GlobalOnly` marks a global-only scan.
- **Prevention:** `CaptureWorkflowTests` locks global inclusion, `global` filtering, per-instance exclusion, `GlobalOnly` and blank-instance refusal; `CaptureCommandTests` covers `--instance global` listing and opening…
