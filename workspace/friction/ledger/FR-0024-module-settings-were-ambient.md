# FR-0024: Module settings were ambient

- **Status:** fixed
- **Severity:** p1
- **Area:** module/settings
- **Found:** 2026-11-27
- **Fixed:** 2026-12-07
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleOptionsTests.cs
- **Commit:** rook@096aa9e
- **Commit:** rook@609d6b8
- **Commit:** rook-modules@d2b91d7
- **Source:** `reports/platform-generations.md`; scoped-settings pass, 2026-12-07; no public issue

## Symptom

A module could read any launcher setting or environment key through `ModuleOptions`; nothing
declared what it used. Scoping was added in November, but the unscoped fallback and consumer reads
survived until the December cleanup, so a rename or a new secret could still change a module's
behavior without a test or manifest change.

## Cause

Configuration was ambient: the options object exposed the whole surface instead of the module's
declared slice, and the legacy fallback stayed reachable.

## Resolution

Modules declare the settings they consume; `WithSettings` provides only those keys, and an
undeclared read is refused. The November mechanism was completed by removing the unscoped fallback
and migrating Discord and Library to the scoped surface.

## Prevention

`ModuleOptionsTests` asserts declared access and the refusal, so a module cannot silently widen its
configuration surface. It does not assert that `LauncherModuleLoader` still calls `WithSettings` for
every manifest; that loader integration test is still missing. This is attenuation, not a sandbox: a
trusted module can still call `Environment.GetEnvironmentVariable` directly.
