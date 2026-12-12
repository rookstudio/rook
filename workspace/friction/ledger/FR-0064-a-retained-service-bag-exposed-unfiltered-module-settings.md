# FR-0064: A retained service bag exposed unfiltered module settings

- **Status:** fixed
- **Severity:** p2
- **Area:** module/settings
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@718e988
- **Guard:** test: rook/tests/Re.Modules.Tests/DynamicCommandOwnershipTests.cs
- **Source:** `src/Re.Modules/LauncherModuleLoader.cs`; `src/Re.Module.Contracts/ModuleContracts.cs`

## Symptom

A module could keep `builder.Services` from `Register` and later read the host's unfiltered
`ModuleOptions.Configuration`, including settings its manifest never declared. `Setting(name)`
still refused undeclared names, but the public dictionary was reachable through the bag.

## Cause

The loader temporarily replaced the staged bag's options with the manifest-scoped view, then
restored the unfiltered host record in `finally` and absorbed the staged bag into the live one.
The module's retained reference therefore saw the host record after registration.

## Resolution

The restored host record is removed from the staged bag before absorption. The live bag keeps its
own unfiltered instance for the next module's fork, while a module that retained its builder cannot
read it after registration.

## Prevention

`ARetainedServiceBagDoesNotExposeUnfilteredSettings` loads a probe module with one declared setting
and one undeclared secret, then verifies the retained bag exposes neither.
