# FR-0140: Module signer dropped command roots and platforms from the payload

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/release
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** check: rook/scripts/check-module-signing.sh
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleSignatureVersionTests.cs
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleSignatureVersionTests.cs
- **Source:** `rook/scripts/sign-module.sh`, `rook/src/Re.Modules/ModuleTrust.cs`

## Symptom

A module manifest declaring `contributes.commandRoots` or `platforms` signed by the shell signer
would fail verification because the C# canonical payload included lines the shell signer never
wrote. The mismatch only surfaced when a signed package was verified against the real loader.

## Cause

The command-root declaration and signature version 5 were added to `ModuleSignaturePayload.Canonical`
without updating the shell signer or the hermetic signing check. The fixture had no command roots
or platforms, so the drift passed the gate.

## Resolution

`sign-module.sh` now emits the sorted `commandRoot` lines for version 3 and later and, for version
5, the sorted `platforms` line. Signature version 5 binds declared platforms; pinned trust requires
version 4 generally and version 5 when platforms are declared. `ModuleManagementOperations.Pack`
signs version 5 as well.

## Prevention

`check-module-signing.sh` signs a fixture with command roots and platforms, rebuilds the exact
canonical bytes and rejects tampering with both. Both signature-version test suites cover the v5
canonical text and pinned refusal of a v4 signature with platforms. `rook/gate.sh` runs the shell
check.
