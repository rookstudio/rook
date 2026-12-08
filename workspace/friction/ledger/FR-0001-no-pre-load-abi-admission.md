# FR-0001: A module contract version was admitted before the ABI was checked

- **Status:** fixed
- **Severity:** p0
- **Area:** sdk/contracts
- **Found:** 2026-12-04
- **Fixed:** 2026-12-04
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleAbiTests.cs
- **Guard:** contract: rook-core/contracts.lock.json
- **Commit:** rook@5dac8e1
- **Source:** `reports/hytale-integration-2026-12-04.md` §1.2

## Symptom

A module built against `Re.Module.Contracts` 1.1.0 installed into a host carrying 1.0.0 and died at
load: `Could not load file or assembly 'Re.Module.Contracts, Version=1.1.0.0'`. The manifest said
`minHostApi: 1`, so admission let it through.

## Cause

Admission compared a manifest integer, not the assembly reference the module actually binds to. The
contract version and the assembly version were different things with one check.

## Resolution

Contract 2 requires a pre-load PE inspection of the module and its dependencies (`ModuleAbi`). The
host refuses the package before loading it, and `rl --version` reports the launcher, module-contract
and contracts-assembly versions separately.

## Prevention

`ModuleAbiTests` exercises the refusal with a mismatched reference. `rook-core/contracts.lock.json`
turns a silent ABI surface change into a gate failure.
