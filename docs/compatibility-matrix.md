# Host and module compatibility matrix

Status: current · Owner: rook · Read next: [`module-schema.md`](module-schema.md)

This page is the single owner of the compatibility numbers a module and the launcher must agree on.
`scripts/check-compatibility-matrix.sh` reads the source constants and fails when a value here drifts.
Version history belongs to [`../../rook-core/docs/versioning.md`](../../rook-core/docs/versioning.md);
field semantics belong to [`module-schema.md`](module-schema.md); verified game and platform coverage
belongs to [`support-matrix.md`](support-matrix.md). This page does not repeat them.

## Matrix

Every value below is checked against the named source constant. The marker on each row is the
machine-read copy; edit the constant and this row in the same change.

| Surface | Current value |
|---|---|
| Host module API (`ModuleContract.Version`) | `5` <!-- check: module.contract=5 --> |
| Contract assembly (`ModuleAbi.ContractAssembly`) | `Re.Module.Contracts` <!-- check: module.contract-assembly=Re.Module.Contracts --> |
| Assembly contract stamp (`LauncherModuleContractAttribute`) | `LauncherModuleContract` <!-- check: module.contract-stamp=LauncherModuleContract --> |
| Manifest file (`ModuleManifest.FileName`) | `module.json` <!-- check: manifest.file=module.json --> |
| Manifest schema, current (`ModuleManifest.CurrentSchemaVersion`) | `5` <!-- check: manifest.schema.current=5 --> |
| Manifest schema, minimum accepted (`ModuleManifest.MinimumSchemaVersion`) | `5` <!-- check: manifest.schema.minimum=5 --> |
| `minHostApi` default (`ModuleManifest.MinHostApi`) | `1` <!-- check: manifest.minhostapi.default=1 --> |
| Generated module `minHostApi` (`ModuleTemplate.MinimumHostApi`) | `5` <!-- check: template.minimum-host-api=5 --> |
| SDK package line (`ModuleTemplate.DefaultContractsVersion`) | `0.1.0-pre` <!-- check: sdk.package-line=0.1.0-pre --> |
| Package format (`ModuleDescriptorCanonical.CurrentPackageFormat`) | `2` <!-- check: package.format=2 --> |
| Signature version (`ModuleDescriptorCanonical.CurrentSignatureVersion`) | `6` <!-- check: signature.version=6 --> |
| Execution modes (`ModuleExecution`) | `in-process` <!-- check: execution.modes=in-process --> |
| Distributions (`ModuleDistributions`) | `bundled`, `registry` <!-- check: distribution.values=bundled,registry --> |
| Module kinds (`ModuleKinds`) | `game`, `extension` <!-- check: kind.tokens=game,extension --> |
| Platform tokens (`ModulePlatforms`) | `linux`, `windows`, `macos`, `freebsd`, `android`, `ios` <!-- check: platform.tokens=linux,windows,macos,freebsd,android,ios --> |
| Trust modes (`ModuleTrustMode`) | `permissive`, `pinned` <!-- check: trust.modes=permissive,pinned --> |

Manifest schema `5`, package format `2` and signature version `6` are exact. There is no legacy
schema fallback: a manifest that omits `schemaVersion` or declares another schema/package format is
refused. An absent `minHostApi` reads as the default in the table; an absent `kind` reads as an
extension; an absent `distribution` reads as bundled; an absent `execution` reads as in-process.
The host accepts `1 <= minHostApi <= ModuleContract.Version`.

## What a module must declare per host API

`minHostApi` records the minimum host API a module needs. It is not a negotiation: the loader still
reads the `Re.Module.Contracts` reference from the assembly's PE metadata before loading it, and the
post-load `LauncherModuleContractAttribute` stamp must equal the host contract. A module built
against another contract is refused before any of its types run.

| Declared `minHostApi` | What the module declares | Admission |
|---|---|---|
| 1 | `minHostApi` may be omitted (the default above); schema 5 is still required | The PE reference and stamp still require contract 5 |
| 2 | `"minHostApi": 2`; schema 5 declarations | The PE reference and stamp still require contract 5 |
| 3 | `"minHostApi": 3`; schema 5 game declarations with `contributes.games`; typed `requires` | The PE reference and stamp still require contract 5 |
| 4 | `"minHostApi": 4`; schema 5 game declarations with `contributes.games`; `contributes.commandRoots` for lazy command participation; typed `requires` | The PE reference and stamp still require contract 5 |
| 5 | `"minHostApi": 5` (generated default); schema 5 declarations; signature version 6; package format 2; data-only manifest and descriptor validation | The PE reference and stamp require contract 5; only an exact v6 descriptor signature is accepted under pinned trust |

## Checked manifests

`scripts/check-compatibility-matrix.sh` validates every checked-in manifest below `samples/*/` and
`modules/*/` against this page: exact schema 5, package format 2, `minHostApi` at or below the host
contract, an optional `contractVersion` equal to it, an accepted signature version if present, and
only the documented kind, distribution, execution and platform tokens. Build artifacts are not
checked; they are outputs, not declarations.
