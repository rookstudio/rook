# FR-0019: A new command required six hand-written edits
- **Status:** fixed · **Severity:** p2 · **Area:** sdk/commands · **Found:** 2026-12-04 · **Fixed:** 2026-12-10
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/CommandRegistrationTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleModuleTests.cs
- **Source:** `reports/hytale-integration-2026-12-04.md` §2.11
- **Symptom:** Adding one Hytale command meant a command class, an input record, an `AddCommand<T>` registration, a switch branch, a payload record and a string `PayloadType`.
- **Cause:** The builder exposes `AddCommand<T>` only: no assembly scanning, typed handler or payload attribute, so the mapping is manual and drifts.
- **Resolution:** `CommandRegistrationExtensions.AddCommandsFromAssembly` scans an assembly for `[Command]` types and registers each through the existing `IPluginBuilder.AddCommand<TCommand,TIn,TOut>`.
- **Prevention:** `CommandRegistrationTests` proves the scanner registers only commands whose constructor takes the requested service and leaves another service's command alone.
