# FR-0003: The launch was planned twice and identified by a string

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/launch
- **Found:** 2026-12-04
- **Fixed:** 2026-12-05
- **Guard:** test: rook/tests/Re.Application.Tests/Launching/LaunchWorkflowTests.cs
- **Guard:** contract: rook/contracts.lock.json
- **Commit:** rook-core@37f4dc8
- **Commit:** rook-core@94345a3
- **Commit:** rook@5dac8e1
- **Source:** `reports/ss14-integration-2026-12-05.md` §1.4; `reports/hytale-integration-2026-12-04.md` §2.4, §2.5

## Symptom

`LaunchWorkflow` called `DescribeAsync`, then `StartAsync`, and SS14 resolved the server, engine and
content again inside the start path. Identity was a raw string with `""` as the anonymous sentinel.
Preview returned consent text but not the approved description, and the environment was assembled
twice because `LaunchDescription` did not carry one.

## Cause

The start path had no authoritative plan, and the identity and environment were primitive fields
rather than typed parts of that plan.

## Resolution

`LaunchIdentity` is `Default`, `Named(id)` or `Anonymous`. `LaunchPreview` carries the exact
`LaunchDescription`, including a non-secret `Environment` dictionary. `StartAsync` must start the
approved description verbatim.

## Prevention

`LaunchWorkflowTests.PreviewAndApprovedLaunchShareTheExactDescription` asserts the preview and the
approved launch use the same description object and environment.
