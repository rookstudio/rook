# FR-0008: The shared contract DLL shipped inside every module

- **Status:** fixed
- **Severity:** p0
- **Area:** module/packaging
- **Found:** 2026-12-04
- **Fixed:** 2026-12-04
- **Guard:** gate: rook/scripts/check-module-provenance.sh
- **Commit:** rook@5dac8e1
- **Source:** `reports/hytale-integration-2026-12-04.md` §3.4

## Symptom

The installed Hytale package contained `Re.Module.Contracts.dll` (201 KB). The shell provenance
check classified it as `module`, because `Re.Module.*` matched before the platform-contract case,
while the C# sharing policy classified it as shared. The two classifiers disagreed about the same
assembly.

## Cause

Two classification lists with different ordering, used by packaging and by the loader.

## Resolution

One classifier: `platform-contract` is matched before `Re.Module.*`, and `--strip` removes shared
assemblies from a package. Scoped `ModuleVersion` keeps referenced shared assemblies at the host
version instead of re-versioning every copy.

## Prevention

`check-module-provenance.sh` strips and then fails if a host-owned assembly remains; its classifier
self-checks pin the boundary cases.
