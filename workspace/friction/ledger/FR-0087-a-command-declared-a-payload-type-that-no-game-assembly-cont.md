# FR-0087: A command declared a payload type that no game assembly contained
- **Status:** fixed · **Severity:** p1 · **Area:** sdk/commands · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** check: rook-games/gate.sh
- **Guard:** test: rook/tests/Re.Cli.Tests/CommandPayloadTypeTests.cs
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleConformanceTests.cs
- **Source:** `rook-games/games/hoyo/modules/Re.Module.HoYo/HsrCommands.cs`; `rook-games/games/hoyo/modules/Re.Module.HoYo/ZzzCommands.cs`; `rook-modules/modules/Re.Module.Steam/SteamCommands.cs`
- **Symptom:** A command could carry a `PayloadType` string naming a type that did not exist in its assembly. HSR, Genshin, Honkai and ZZZ named `*StatusView`/`*SetupView`/`*PlayView`/`*OpenView` records that were never declared…
- **Cause:** `PayloadType` was a free-form string. The existing `CommandPayloadTypeTests` scanned only a fixed set of loaded assemblies, so a game module outside that set could advertise a name no client could resolve.
- **Resolution:** Added `Re.Abi.PayloadAttribute` (`[Payload(typeof(...))]`) and migrated every built-in command to it. `CommandDeclarationBuilder` derives the catalog name from `Type.Name` and rejects generic, abstract, interface, by-ref-like and `void` payloads.
- **Prevention:** `rook-games/gate.sh` now compiles every game command declaration, so a missing payload type fails the gate. `CommandPayloadTypeTests` resolves every declared typed payload, and `ModuleConformanceTests` covers the invalid-type diagnostic.
