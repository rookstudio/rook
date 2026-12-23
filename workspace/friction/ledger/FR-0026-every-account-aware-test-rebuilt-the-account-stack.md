# FR-0026: Every account-aware test rebuilt the account stack
- **Status:** fixed · **Severity:** p2 · **Area:** module/testing · **Found:** 2026-12-10 · **Fixed:** 2026-12-10
- **Guard:** test: rook/tests/Re.Module.Testing.Tests/ModuleTestHostTests.cs
- **Source:** no public issue
- **Symptom:** `ModuleTestHost` is meant to assemble the real host and the real CLI over a module's declarations with only external I/O substituted. Account-aware games still had to build an `AccountRepository`, an `AccountService`…
- **Cause:** The host seeded store, events, jobs, paths, kernel, process, Java and HTTP services, but not the account seams. `ModuleTestHostOptions.Settings` was explicit-only, even though the manifest already declares the setting names.
- **Resolution:** `ModuleTestHost.StartAsync` now seeds `AccountRepository`, `IAccountDirectory`, `AccountService`, `IAccountSessionBroker` and `IAccountRegistrar` over the host store, provider registry and root vault, preserving any service a test supplied first.
- **Prevention:** `ModuleTestHostTests.SeedsTheAccountStack` asserts the concrete directory, one shared broker/service, the registrar, and the absence of `ISecretVault` from the service bag. `ModuleTestHostTests.AccountSeedingCanBeDisabled` keeps the absence path testable.
