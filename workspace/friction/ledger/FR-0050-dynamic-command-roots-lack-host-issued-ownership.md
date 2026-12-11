# FR-0050: dynamic command roots lack host-issued ownership

- **Status:** open
- **Severity:** p1
- **Area:** module/commands
- **Found:** 2026-12-11
- **Source:** `rook-core/src/Re.Contracts.Commands/DynamicCommands.cs`

## Symptom

The CLI verifies that a dynamic command lives under its source's declared root, but cannot
verify that the registering module owns that root. Duplicate source IDs are now refused and
queries have a deadline; neither change grants ownership or isolates provider code.

## Cause

The registry receives source instances without an authenticated module owner or a host-issued
root grant. Legacy module manifests do not declare dynamic command roots.

## Next

Bind source admission to the loader's verified module identity and a unique root grant. Define
compatibility for existing root names, then cover unauthorized claims, competing registrations,
registration rollback and generation reload through the real loader. Keep the deadline as a
caller-latency bound, not a claim of process isolation.
