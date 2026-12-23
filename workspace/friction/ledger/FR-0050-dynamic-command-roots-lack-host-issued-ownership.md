# FR-0050: dynamic command roots lack host-issued ownership
- **Status:** fixed · **Severity:** p1 · **Area:** module/commands · **Found:** 2026-12-11 · **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Modules.Tests/DynamicCommandOwnershipTests.cs
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleUnloadTests.cs
- **Commit:** rook@718e988
- **Source:** `rook-core/src/Re.Contracts.Commands/DynamicCommands.cs`
- **Symptom:** The CLI verified that a dynamic command lived under its source's declared root, but could not verify that the registering module owned that root.
- **Cause:** The registry received source instances without an authenticated module owner or a host-issued root grant. Legacy module manifests do not declare dynamic command roots.
- **Resolution:** The loader now issues a root grant only after the module's registration window closes. A source is admitted only when its `CommandRoot` equals one of the module's verified `ILauncherModule.Groups` names and no earlier module in the same generation owns that root.
- **Prevention:** `DynamicCommandOwnershipTests` loads the fixture through the real `LauncherModuleLoader` and covers an authorized source, a root outside the module's groups, two modules competing for one root, a source that removes another module's source and reuses its id…
