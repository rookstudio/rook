# FR-0131: Provider registries had no common lifecycle or policy
- **Status:** fixed · **Severity:** p1 · **Area:** module/registry · **Found:** 2026-12-13 · **Fixed:** 2026-12-13
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ProviderRegistryTests.cs
- **Guard:** test: rook/tests/Re.Modules.Tests/ProviderLifecycleTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Netplay.Tests/ProviderRegistryMigrationTests.cs
- **Source:** `rook/src/Re.Module.Contracts/Providers/ProviderRegistry.cs`; `rook/src/Re.Modules/LauncherModuleLoader.cs`; `rook/src/Re.Modules/ModuleContributionApplication.cs`
- **Symptom:** Accounts, share adapters, netplay adapters, server browsers, party providers and game cards each had a bespoke registry. Duplicate handling, ordering, removal, revision/events and diagnostics differed…
- **Cause:** Registration was treated as an early side effect with no owner. The loader rolled back a rejected module by taking reference snapshots, but successful module additions had no cleanup path.
- **Resolution:** `ProviderRegistry<TKey,TProvider>` now owns duplicate policy, stable priority/registration order, revision/events, conflict diagnostics, owner-scoped removal and `ProviderRegistration` handles. Account/share/netplay/server/party registries wrap it; game status uses it internally.
- **Prevention:** `ProviderRegistryTests` pins duplicate policies, handle scoping, owner removal, ordering and revision/event behavior. `ProviderLifecycleTests` covers account/share handles, netplay/server/ party/game-status cleanups, reverse order, idempotent unload and replacement safety.
