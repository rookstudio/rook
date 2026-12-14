# FR-0145: Pinned startup could skip revocation and mix key roles

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/trust
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Cli.Tests/ModuleTrustTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/ModuleRegistryTests.cs
- **Guard:** test: rook/tests/Re.Modules.Tests/ModuleTrustMultiKeyTests.cs
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/src/Re.Cli.App/Program.cs`, `rook/src/Re.Modules/LauncherModuleLoader.cs`, `rook/src/Re.Modules/Management/ModuleRegistryLoader.cs`

## Symptom

Pinned startup failed open when no verified revocation cache was available, a digest-revoked entry
could be bypassed when the manifest omitted its digest, and registry verification accepted the
modular trust anchor as a registry-role key.

## Cause

Revocation enforcement was attached only to some call sites and depended on an explicit flag or
cache presence. Revocation lookup matched only manifest-declared digests. Registry verification
fell back to module keys even when a distinct registry anchor was configured.

## Resolution

Pinned startup and daemon generation set `RequireRevocation = true`; `LauncherModuleLoader` fails
closed for pinned trust without revocation evidence while an explicit revocation path still loads
first. Revocation matching uses the actual entry-assembly digest when the manifest omits `sha256`.
Registry verification separates registry anchors from module keys and uses the legacy fallback only
when no registry anchor exists.

## Prevention

`ModuleTrustTests`, `ModuleRegistryTests` and `ModuleTrustMultiKeyTests` cover missing-cache
refusal, digest-selective revocation, role separation and legacy compatibility; `rook/gate.sh` runs
them.
