# FR-0096: Diagnostics and captures need a default instance for a single-install game

- **Status:** open
- **Severity:** p2
- **Area:** game/hoyo
- **Found:** 2026-12-13
- **Source:** `rook/src/Re.Application/Diagnostics/DiagnosticsWorkflow.cs`, `rook/src/Re.Application/Captures/CaptureWorkflow.cs`

## Symptom

`DiagnosticsWorkflow.DiagnoseAsync` rejects an empty `InstanceId` outright, and the capture surface
requires callers to name an instance when a game has roots. A HoYo install has no platform instance
model, so `rl diagnose` and `rl captures list` force the user to know and type the private token
`install`. The content surface already has a shared constant for exactly this case.

## Cause

The single-install convention lives only in `ContentInstanceIds.Single`; diagnostics and captures
have no equivalent default-target rule. A game contribution cannot say "this is my one instance"
in a way those workflows consult, so every instance-less game would otherwise invent a token and
the user must guess it.

## Next

Define one default-target convention shared by diagnostics, captures and content (for example let a
`--instance` default to the single published instance when the game contributes none), and make the
workflows resolve it before validating. HoYo already publishes `install`; the platform should not
require it to be typed.
