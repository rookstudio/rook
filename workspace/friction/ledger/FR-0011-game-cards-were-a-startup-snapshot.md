# FR-0011: A game card was a startup snapshot

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/presentation
- **Found:** 2026-12-04
- **Fixed:** 2026-12-07
- **Guard:** test: rook/tests/Re.Application.Tests/Product/GameStatusRegistryTests.cs
- **Commit:** rook@ba1d3fe
- **Commit:** rook-modules@c5afd80
- **Source:** `reports/hytale-integration-2026-12-04.md` §2.3

## Symptom

`ILauncherGame` was registered at startup. Steam read its catalog synchronously and added a card
per application; Hytale created instances later through commands. The platform had no way to
refresh or add a card, so late games showed one empty card and `Instances = []`.

## Cause

The catalog was a registration-time list, not a live provider.

## Resolution

`GameStatusRegistry` queries providers on demand, so a module can publish cards after startup and
the overview refreshes without a restart. Library and netplay sessions became durable alongside it.

## Prevention

`GameStatusRegistryTests` covers multiple providers, provider queries and the neutral projection;
the desktop payload schema is generated and checked against it.
