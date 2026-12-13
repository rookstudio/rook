# FR-0133: Refused point verdicts were visible only inside the plugin

- **Status:** fixed
- **Severity:** p1
- **Area:** module/extension
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleHealthTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/CliAppTests.cs
- **Source:** `rook/src/Re.Host/PluginHost.cs`; `rook/src/Re.Modules/ModuleHealth.cs`; `rook/src/Re.Cli/Commands/PluginListCommand.cs`

## Symptom

A contribution refused for trust, conflict, misconfiguration or an unknown point produced a
`ContributionStatus`, but the operator could only see it from inside the contributing plugin
through `IActivationContext.Diagnostics`. `rl module list --health` reported the plugin as active
and healthy, and `rl plugin list` showed only state and trust. A broken provider point therefore
looked like a working composition until its consumer silently fell back.

## Cause

The broker recorded verdicts per plugin and exposed them through the activation context, but no
composition root copied them to module health or the plugin inventory. The status API was treated
as a plugin-author convenience rather than an operator diagnostic.

## Resolution

`ModuleHealthRegistry.ObserveDiagnostics` copies non-honored, non-superseded verdicts to the module
that declared the plugin and degrades a loaded module to `degraded`. Both the one-shot composition
and each daemon generation call it after `ObserveHost`.

`rl plugin list --diagnostics` adds the same refused verdicts to the plugin inventory and JSON
payload. Honored and superseded contributions stay quiet so a normal conflict winner is not
reported as a failure.

## Prevention

`ModuleHealthTests` builds a signed point with an unsigned contributor and asserts the trust
verdict lands on the contributing module, not on the point owner. `CliAppTests` asserts the table
and JSON surfaces carry the point id, source, verdict and reason.
