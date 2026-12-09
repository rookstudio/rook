# FR-0026: Every account-aware test rebuilt the account stack

- **Status:** fixed
- **Severity:** p2
- **Area:** module/testing
- **Found:** 2026-12-10
- **Fixed:** 2026-12-10
- **Guard:** test: rook/tests/Re.Module.Testing.Tests/ModuleTestHostTests.cs
- **Source:** no public issue

## Symptom

`ModuleTestHost` is meant to assemble the real host and the real CLI over a module's declarations
with only external I/O substituted. Account-aware games still had to build an `AccountRepository`,
an `AccountService`, an `IAccountDirectory`, an `IAccountSessionBroker`, an `IAccountRegistrar` and a
credential vault by hand, then remember to publish every interface. Settings had the same problem:
each fixture copied a `module.json` setting list into `ModuleTestHostOptions.Settings`, so a new
setting could pass the test and fail the real loader.

The same duplication is waiting for every future game that adds accounts, and the next auth format
will make the stack larger rather than smaller.

## Cause

The host seeded store, events, jobs, paths, kernel, process, Java and HTTP services, but not the
account seams. `ModuleTestHostOptions.Settings` was explicit-only, even though the manifest already
declares the setting names. `TestAccounts` existed in the same project but was opt-in, so the default
composition was less real than its name implied.

## Resolution

`ModuleTestHost.StartAsync` now seeds `AccountRepository`, `IAccountDirectory`, `AccountService`,
`IAccountSessionBroker` and `IAccountRegistrar` over the host store, provider registry and root
vault, preserving any service a test supplied first. `SeedAccountServices = false` keeps a test that
deliberately omits the accounts module honest. The credential vault stays off `ModuleServices` so a
module still reaches secrets only through its scoped activation context.

`ModuleTestHostOptions.ManifestPath` reads the `settings` array from `module.json` (file or containing
directory) when the caller did not pass an explicit `Settings` list. Explicit settings still win, and
a pre-seeded `ModuleOptions` remains the last fallback.

## Prevention

`ModuleTestHostTests.SeedsTheAccountStack` asserts the concrete directory, one shared broker/service,
the registrar, and the absence of `ISecretVault` from the service bag.
`ModuleTestHostTests.AccountSeedingCanBeDisabled` keeps the absence path testable.
`ModuleTestHostTests.ReadsDeclaredSettingsFromAManifestPath` writes a real manifest and asserts the
declared/undeclared split. The guards make the default composition the one a new game fixture gets,
instead of a convention each fixture re-implements.
