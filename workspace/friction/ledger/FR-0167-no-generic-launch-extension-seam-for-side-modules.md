# FR-0167: No generic launch extension seam for side modules

- **Status:** fixed
- **Severity:** p1
- **Area:** contracts/launch
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook/tests/Re.Application.Tests/Launching/LaunchExtensionWorkflowTests.cs
- **Guard:** test: rook/tests/Re.Module.Testing.Tests/LaunchExtensionWiringTests.cs
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/LaunchExtensionConformanceTests.cs
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/src/Re.Application/Launching/LaunchWorkflow.cs`

## Symptom

An installed module could contribute an account provider for a game session capability, but it
could not alter a game's launch (arguments, environment, executable, hooks or pre-launch file
patches) without editing that game module. A future unofficial offline/patching module for a
first-party game would therefore need hooks inside the game module, and games that re-resolve their
description in `StartAsync` rejected any external description change.

## Cause

`LaunchWorkflow` treated the `ILaunchable.DescribeAsync` result as final. There was no
module-registration contribution for launch behavior, no preview/pure vs approved/effectful split,
and no way to apply an extension at the process boundary without breaking a game's own
preview-versus-start consistency check.

## Resolution

Added the generic `ILaunchExtension` contract and `LaunchExtensionRegistry` in
`Re.Module.Contracts`, `IModuleBuilder.AddLaunchExtension`, staged loader/admission wiring and
`ModuleServices` seeding. `LaunchWorkflow` runs registered extensions in deterministic id order
before validation, preview and consent; host-owned `Secrets` and `Ownership` are restored;
extension failures become `launch.extension-failed`. Approved launches run `PrepareAsync` after
recovery and before any hook or main process. The game receives its original resolution for its
re-resolution check while `ApprovedStarter` starts the effective extension-transformed process at
the kernel boundary. Consent names the applied extension ids. No game module was changed; an
installed module can now extend access and patch files for any target from the side.

## Prevention

Workflow tests cover preview/approval transformations with a re-resolution-checking fake game,
pure preview vs approved `PrepareAsync`, failure before process start, deterministic ordering,
duplicate/blank id rejection, and Secrets/Ownership non-override. Module-testing wiring proves a
module contribution reaches the shared workflow registry; conformance tests reject duplicate and
blank ids.
