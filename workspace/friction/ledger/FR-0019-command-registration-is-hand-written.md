# FR-0019: A new command required six hand-written edits

- **Status:** open
- **Severity:** p2
- **Area:** sdk/commands
- **Found:** 2026-12-04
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
