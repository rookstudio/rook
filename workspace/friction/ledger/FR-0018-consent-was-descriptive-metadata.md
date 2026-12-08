# FR-0018: Consent is descriptive metadata

- **Status:** open
- **Severity:** p2
- **Area:** sdk/consent
- **Found:** 2026-12-04
- **Source:** `reports/hytale-integration-2026-12-04.md` §2.10

## Symptom

`ParamEffect` and `OptionAttribute.Requires` describe what a command can do, but the runtime does
not enforce them. Handlers manually check `--allow-write`, `--yes`, `--allow-launch` and
`--allow-delete`; Hytale repeated that check in five places, and a new handler can forget one. A
handler that omits the check can write, launch or delete without the declared consent flag.

## Cause

Consent is a declaration for the surface, not a gate in the command adapter.

## Next

Add `IConsentGate.Require(Effect, flag, message)` or `[RequiresConsent(Effect.Write,
nameof(AllowWrite))]` and enforce it centrally. Add a conformance test that every command declaring
an effect has a reachable consent check.
