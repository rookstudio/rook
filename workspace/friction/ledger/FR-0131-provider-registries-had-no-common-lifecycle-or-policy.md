# FR-0131: Provider registries had no common lifecycle or policy

- **Status:** fixed
- **Severity:** p1
- **Area:** module/registry
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ProviderRegistryTests.cs
- **Guard:** test: rook/tests/Re.Modules.Tests/ProviderLifecycleTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Netplay.Tests/ProviderRegistryMigrationTests.cs
- **Source:** `rook/src/Re.Module.Contracts/Providers/ProviderRegistry.cs`; `rook/src/Re.Modules/LauncherModuleLoader.cs`; `rook/src/Re.Modules/ModuleContributionApplication.cs`

## Symptom

Accounts, share adapters, netplay adapters, server browsers, party providers and game cards each
had a bespoke registry. Duplicate handling, ordering, removal, revision/events and diagnostics
differed, and a module generation could unload while its providers stayed in the live composition.
Validation and a later generation could therefore observe entries from a module that was no longer
loaded.

## Cause

Registration was treated as an early side effect with no owner. The loader rolled back a rejected
module by taking reference snapshots, but successful module additions had no cleanup path.
`ProviderLifecycle` had no handle to withdraw exactly the entry one registration created.

## Resolution

`ProviderRegistry<TKey,TProvider>` now owns duplicate policy, stable priority/registration order,
revision/events, conflict diagnostics, owner-scoped removal and `ProviderRegistration` handles.
Account/share/netplay/server/party registries wrap it; game status uses it internally. Legacy
`Register`/`Add` methods stay void for compatibility; `*WithOwner` forms return handles.

`LauncherModuleSet.Track` records handles/cleanups and runs them in reverse order on unload. The
loader tracks netplay/server/party/game-status additions by reference; the composition tracks
account/share handles. A stale generation cannot remove a replacement provider with the same id.

## Prevention

`ProviderRegistryTests` pins duplicate policies, handle scoping, owner removal, ordering and
revision/event behavior. `ProviderLifecycleTests` covers account/share handles, netplay/server/
party/game-status cleanups, reverse order, idempotent unload and replacement safety.
