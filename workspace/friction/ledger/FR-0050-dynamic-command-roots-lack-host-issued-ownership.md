# FR-0050: dynamic command roots lack host-issued ownership

- **Status:** fixed
- **Severity:** p1
- **Area:** module/commands
- **Found:** 2026-12-11
- **Fixed:** 2026-12-12
- **Commit:** rook@718e988
- **Guard:** test: rook/tests/Re.Modules.Tests/DynamicCommandOwnershipTests.cs
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleUnloadTests.cs
- **Source:** `rook-core/src/Re.Contracts.Commands/DynamicCommands.cs`

## Symptom

The CLI verified that a dynamic command lived under its source's declared root, but could not
verify that the registering module owned that root. Duplicate source ids were refused and queries
had a deadline; neither change granted ownership or isolated provider code.

## Cause

The registry received source instances without an authenticated module owner or a host-issued
root grant. Legacy module manifests do not declare dynamic command roots.

## Resolution

The loader now issues a root grant only after the module's registration window closes. A source
is admitted only when its `CommandRoot` equals one of the module's verified
`ILauncherModule.Groups` names and no earlier module in the same generation owns that root. The
grant records the module id, the root and the source id; a source that mutates either identity
after admission is no longer returned as admitted. The recipes module needed no change: its
`recipe` group already names the root it contributes.

The host-issued grant is a uniqueness and identity record, not a sandbox. A trusted in-process
module can still execute code directly; the guard exists so a second module cannot silently
shadow or replace another module's command surface.

## Prevention

`DynamicCommandOwnershipTests` loads the fixture through the real `LauncherModuleLoader` and
covers an authorized source, a root outside the module's groups, two modules competing for one
root, a source that removes another module's source and reuses its id, registration rollback, a
mutated root after the grant, and a fresh generation reusing the root after unload.
`ModuleUnloadTests` keeps the unload path honest. The CLI and command catalog read only
`LauncherModuleSet.AdmittedDynamicSources`, so an ungranted source never reaches a surface.

The deadline in `DynamicCommandTests` remains a caller-latency bound, not a claim of process
isolation.
