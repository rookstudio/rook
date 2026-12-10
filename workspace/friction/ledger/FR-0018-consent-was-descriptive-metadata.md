# FR-0018: Consent is descriptive metadata

- **Status:** accepted
- **Severity:** p2
- **Area:** sdk/consent
- **Found:** 2026-12-04
- **Guard:** test: rook/tests/Re.Module.Testing.Tests/CommandBindingTests.cs
- **Source:** `reports/hytale-integration-2026-12-04.md` §2.10

## Symptom

`ParamEffect` and `OptionAttribute.Requires` describe what a command can do, but the runtime does
not enforce them. Handlers manually check `--allow-write`, `--yes`, `--allow-launch` and
`--allow-delete`; Hytale repeated that check in five places, and a new handler can forget one. A
handler that omits the check can write, launch or delete without the declared consent flag.

## Cause

Consent is a declaration for the surface, not a gate in the command adapter.

## Decision

`OptionAttribute.Requires` and `FlagAttribute.Requires` are no longer descriptive. The command
adapter maps them to Respect `DependsOn`, so supplying an option without its required sibling is
refused before the handler runs; `CommandBindingTests.RequiresIsEnforcedBeforeTheHandlerRuns`
locks the refusal and the evidence that the handler did not run.

`ParamEffect` remains a surface warning, not an automatic transaction scope. A standalone effect
flag still requires the handler to refuse without it; an automatic proof would need effect-scoped
transactions or a per-handler declaration of every possible mutation, and the platform does not have
that shape. The accepted cost is that a new handler can still forget a standalone `--allow-write` or
`--yes` check. The guard is the central dependency test plus command review; adding `IConsentGate`
without a transaction boundary would move the same manual call into another type.

Exit condition for full enforcement: a command that performs a declared effect without the
corresponding effect flag is refused by the adapter, not by the handler.
