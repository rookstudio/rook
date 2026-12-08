# FR-0002: An unsigned module loaded, but its launch contract was denied

- **Status:** fixed
- **Severity:** p0
- **Area:** sdk/trust
- **Found:** 2026-12-04
- **Fixed:** 2026-12-04
- **Guard:** test: rook/tests/Re.Modules.Tests/LauncherModuleLoaderTests.cs
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleTrustMultiKeyTests.cs
- **Guard:** test: rook/tests/Re.Module.Testing.Tests/ModuleTestHostTests.cs
- **Guard:** contract: rook/contracts.lock.json
- **Commit:** rook@5dac8e1
- **Source:** `reports/hytale-integration-2026-12-04.md` §1.1

## Symptom

In permissive trust an unsigned Hytale module loaded and `rl hytale status` worked, but `play`
failed with `no installed ecosystem claims the process verb`. The module caught that string and
started the process directly, so the diagnostic became control flow.

## Cause

`SubjectKindDeclaration` required `TrustLevel.Signed`, while the loader admitted unsigned modules in
permissive mode. `ModuleTestHost` always seeded modules as `Signed`, so the production disagreement
was invisible in tests.

## Resolution

Permissive trust may contribute subject kinds and launch; pinned trust still refuses an unsigned
package. `LaunchRefusal` is typed, `ModuleTestHost` exposes the trust level, and a denied
contribution is visible before the user runs the command.

## Prevention

`LauncherModuleLoaderTests` loads an unsigned module and asserts the verification level; the
multi-key tests cover the refusal path. The launch contract is in the locked ABI.
