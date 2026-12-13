# FR-0129: Dev tooling rejected the schema the host and template accepted

- **Status:** fixed
- **Severity:** p2
- **Area:** tooling/dev
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook-modules/tests/Re.Module.Dev.Tests/DevAuditPolicyTests.cs
- **Source:** `rook-modules/modules/Re.Module.Dev/DevSnapshots.cs`; `DevOperations.Compat.cs`; `DevAuditPolicy.cs`

## Symptom

A fresh `rl module new` emitted manifest schema 4, but `dev inspect`, `dev diff`, `dev compat`,
`dev audit` and `dev registry add` rejected it or dropped its `requires` ranges. The host accepted
the same manifest; the developer tool contradicted both the host and its own template.

## Cause

Dev carried a private schema ceiling of 3 and read dependencies only from legacy `after` arrays.
When schema 4 split dependency ranges into `requires`, the dev projection was not migrated.

## Resolution

Dev now accepts schemas 1–4, normalizes `requires` plus legacy `after`/`afterOptional` into one
requirement list, and projects those ranges through inspect, diff, audit and registry entries.
Optional hints stay out of eager registry dependencies; publish still requires schema 3 or newer.

## Prevention

`DevAuditPolicyTests` pins schema 4 as valid, schema 5 as invalid, and asserts that required ranges
survive normalization while optional hints are omitted from registry dependencies.
