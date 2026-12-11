# FR-0053: a plugin failure mapped to the wrong module

- **Status:** fixed
- **Severity:** p1
- **Area:** module
- **Found:** 2026-12-11
- **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleHealthTests.cs
- **Source:** `src/Re.Modules/ModuleHealth.cs`

## Symptom

Two installed modules declared the same plugin id. The loader kept the first module's plugin and
reported the later declaration as a warning, but `module list --health` mapped the live plugin
state to the later module. A failure in the first module's plugin therefore showed the second
module as failed and left the real owner as loaded.

## Cause

`ModuleHealthRegistry.ObserveHost` built its owner map with a plain dictionary assignment while
iterating every module's declared plugin list. That list intentionally still contains a module's
rejected duplicate, so the last module won even though the loader had already chosen the first.

## Next

Build the owner map with first-wins semantics, matching the loader's accepted-plugin decision, and
keep rejected plugin ids out of each module's accepted contribution list.

## Resolution

`ObserveHost` uses `TryAdd` for the owner map. The loader now records only accepted plugins on the
`LoadedModule`, so a rejected duplicate cannot become an owner through the health path.

## Prevention

`APluginFailureMapsToTheFirstModuleThatDeclaredIt` builds a real failed plugin in a `PluginHost`,
declares it from two modules, and asserts that only the first module is reported failed.
