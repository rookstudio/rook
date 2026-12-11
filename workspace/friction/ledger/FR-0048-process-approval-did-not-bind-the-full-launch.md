# FR-0048: process approval did not bind the full launch

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/launch
- **Found:** 2026-12-11
- **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Application.Tests/Launching/LaunchWorkflowTests.cs
- **Guard:** test: rook/tests/Re.Kernel.Tests/ProcessSupervisorTests.cs
- **Source:** `src/Re.Application/Launching/LaunchWorkflow.cs`

## Symptom

A module could submit invocation data other than what its launch description presented. The
underlying process supervisor checked effect targets, not the approved templates.

## Cause

Approval covered declared effects but did not bind the module-supplied process request to the
approved description.

## Resolution

The application takes an immutable snapshot and checks the submitted spec at the starter. It
forwards the approved values only. The kernel projects areas and secrets in a single pass;
inserted values are not interpreted as templates. Explicit launch inputs containing known
secret placeholders are refused before credentials are used.

## Prevention

The launch tests check refusal before a journal entry and before credential consumption. The
process tests check that inserted values are not scanned during projection.
