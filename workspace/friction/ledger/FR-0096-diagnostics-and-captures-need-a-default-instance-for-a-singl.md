# FR-0096: Diagnostics and captures need a default instance for a single-install game

- **Status:** fixed
- **Severity:** p2
- **Area:** game/hoyo
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Application.Tests/Product/GameInstanceResolverTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/DiagnoseCommandTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/ContentCommandTests.cs
- **Guard:** test: rook/tests/Re.Application.Tests/Captures/CaptureWorkflowTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeContentTests.cs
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

## Resolution

`GameInstanceResolver` defines the shared default target: an explicit request wins, otherwise the
game's selected instance, otherwise its single published instance, otherwise
`ContentInstanceIds.Single` when the game publishes no instance model; several instances with no
selection is ambiguous. `DiagnosticsWorkflow` resolves an omitted instance through it, validates
explicit ids against the game's published instances and refuses ambiguous games with
`DiagnosticErrorCodes.NoInstance`. The content adapter resolves an omitted instance from the
game's status through the same resolver, treats the legacy `install` token as the active-profile
alias only when unambiguous, and still requires `--game` across two games. Captures treat an
omitted instance as every declared root, and the nullable/global root support from FR-0098 lets a
single-install or user-wide folder appear without typing the private token `install`.

## Prevention

`GameInstanceResolverTests` locks precedence and ambiguity; `DiagnoseCommandTests` covers omitted
instances resolving to the selected, single or legacy single-install target plus unknown/ambiguous
refusals; `ContentCommandTests` covers omitted resolution, `install` alias selection and
cross-game ambiguity; `CaptureWorkflowTests` covers instance/global root filtering and
`RecipeContentTests` covers recipe profile resolution by canonical id or `install` alias.
