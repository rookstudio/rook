# FR-0122: An extension module's provider was invisible to the module it extended

- **Status:** fixed
- **Severity:** p1
- **Area:** module/services
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook-games/games/drg/tests/Re.Module.Drg.Tests/DrgCrossModuleLoaderTests.cs
- **Guard:** test: rook-games/games/drg/tests/Re.Module.Drg.Tests/DrgModuleHostTests.cs
- **Guard:** test: rook/tests/Re.Module.Testing.Tests/ModuleTestHostTests.cs
- **Guard:** test: rook/tests/Re.Host.Tests/BrokerTests.cs
- **Source:** `rook-games/games/drg/modules/Re.Module.Drg/DrgModule.cs`; `rook-games/games/drg/modules/Re.Module.DrgMint/DrgMintModule.cs`; `rook/src/Re.Modules/LauncherModuleLoader.cs`

## Symptom

Installing `drg-mint` beside `drg` produced no Mint asset edits, no provider files, no runtime DLL
and no launch arguments. The official module reported itself as provider-free. The module tests
stayed green because the fixture seeded `IDrgIntegrationProvider` into the service bag before the
official module registered.

## Cause

`LauncherModuleLoader` forks `ModuleServices` for every module and absorbs a successful module's
new keys into the live bag, but it never backfills an earlier fork. `DrgModule` captured its fork
and resolved `services.Find<IDrgIntegrationProvider>()` lazily; `DrgMint` registered later and wrote
the provider into a different fork, so the captured lookup was permanently null. `ModuleTestHost`
used one live bag for one module, and `DrgModuleFixture` pre-seeded the provider, so no test
composed the two modules the way production does.

## Resolution

The provider is now late-bound. `DrgModule` creates a slot during registration; `DrgProductPlugin`
declares `drg/integration@1` and binds the slot during activation; `DrgMint` contributes the
provider statically through that point. The service bag is no longer the extension seam. The test
host forks services per module and absorbs after successful registration, and a loader-level test
copies the two real modules into separate directories, runs `LauncherModuleLoader.Load`, builds the
real `PluginHost`, and asserts the provider reached the DRG slot.

## Prevention

`ModuleTestHostTests` pins both fork directions: a later module sees an earlier module's service,
and an earlier module's captured fork is not backfilled. `DrgCrossModuleLoaderTests` composes the
shipping modules through the real loader, so a service-bag regression fails there instead of
passing through a pre-seeded fixture. The point also has a point-level status (`Ready`,
`Conflicted`, `DeniedByTrust`, `Misconfigured`), and `DrgModuleHostTests` proves two providers
refuse apply rather than silently writing a plain pak.
