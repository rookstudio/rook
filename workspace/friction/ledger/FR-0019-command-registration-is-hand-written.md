# FR-0019: A new command required six hand-written edits

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/commands
- **Found:** 2026-12-04
- **Fixed:** 2026-12-10
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/CommandRegistrationTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/HytaleModuleTests.cs
- **Source:** `reports/hytale-integration-2026-12-04.md` §2.11

## Symptom

Adding one Hytale command meant a command class, an input record, an `AddCommand<T>` registration,
a switch branch, a payload record and a string `PayloadType`. Twenty commands produced twenty
classes, twenty-two input records, twenty switch branches and fourteen payload records; the payload
type could drift without a failing test.

## Cause

The builder exposes `AddCommand<T>` only: no assembly scanning, typed handler or payload attribute,
so the mapping is manual and drifts.

## Next

Add `AddCommandsFromAssembly`, a typed handler and `[Payload(typeof(...))]`, or generate the
registration. Extend conformance to serialize each command's `--json` payload so a new command
cannot ship without a checked shape.

## Resolution

`CommandRegistrationExtensions.AddCommandsFromAssembly` scans an assembly for `[Command]` types and
registers each through the existing `IPluginBuilder.AddCommand<TCommand,TIn,TOut>`. The optional
service-type filter lets one module register each plugin's commands without claiming another
plugin's service. Hytale's hand-written command arrays are gone; `HytaleModuleTests` now derives the
expected routes from the same attributes, so a new command cannot be forgotten. Input records and
payload types remain separate declarations because they have independent parameters and generated
JSON shapes.

## Prevention

`CommandRegistrationTests` proves the scanner registers only commands whose constructor takes the
requested service and leaves another service's command alone. `HytaleModuleTests` compares the
registered routes with every `[Command]` attribute in the module assembly, so a missing or extra
registration fails without a maintained route list.
