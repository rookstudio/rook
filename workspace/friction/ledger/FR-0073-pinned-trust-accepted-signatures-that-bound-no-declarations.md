# FR-0073: Pinned trust accepted signatures that bound no declarations

- **Status:** fixed
- **Severity:** p2
- **Area:** module/trust
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@0ac3bdf
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleSignatureVersionTests.cs
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleSignatureVersionTests.cs
- **Source:** `src/Re.Modules/ModuleTrust.cs`

## Symptom

Pinned trust accepted signature version 2. Version 2 covers every file but not the manifest
declarations the loader acts on, so entry, kind, distribution, execution, settings, capabilities,
dependencies or contributed games could be edited without invalidating the signature.

## Cause

Pinned mode checked that a signature existed and covered sibling files, but the declaration binding
was introduced only in version 3 and was not required by the policy.

## Resolution

Pinned trust requires version 3 and refuses versions 1 and 2 with a message naming the missing
declaration binding. Permissive trust keeps version 2 as whole-file integrity, and version 1 remains
entry-only evidence outside pinned trust. Docs and signed fixtures now state and use version 3.

## Prevention

The verifier test signs the same manifest id, file set and digest with v2 and v3: pinned refuses v2
and admits v3; permissive still admits v2. Existing multi-key and revocation pinned fixtures were
re-signed as v3 rather than weakened.
