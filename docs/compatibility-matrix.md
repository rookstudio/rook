# Host and module compatibility matrix

Status: current · Owner: rook · Read next: [`module-schema.md`](module-schema.md)

Single owner of compatibility numbers. `scripts/check-compatibility-matrix.sh` reads source
constants and fails on drift. Version history: [`../../rook-core/docs/versioning.md`](../../rook-core/docs/versioning.md);
fields: [`module-schema.md`](module-schema.md); coverage: [`support-matrix.md`](support-matrix.md).

## Matrix

Every row is checked; edit the constant and row together.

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

Schema 5, package format 2 and signature version 6 are exact; there is no legacy fallback. An
omitted `schemaVersion` or different schema/package format is refused. Absent `minHostApi` uses the
default; absent `kind` = extension, `distribution` = bundled, `execution` = in-process. Host accepts
`1 <= minHostApi <= ModuleContract.Version`.

## What a module must declare per host API

`minHostApi` records the minimum API a module needs; it is not a negotiation. The loader reads the
`Re.Module.Contracts` reference from PE metadata before load, and the post-load
`LauncherModuleContractAttribute` stamp must equal the host contract. A module built against another
contract is refused before its types run.

| Declared `minHostApi` | What the module declares | Admission |
|---|---|---|
| 1 | `minHostApi` may be omitted (default); schema 5 still required | PE reference and stamp still require contract 5 |
| 2 | `"minHostApi": 2`; schema 5 declarations | PE reference and stamp still require contract 5 |
| 3 | `"minHostApi": 3`; schema 5 game declarations with `contributes.games`; typed `requires` | PE reference and stamp still require contract 5 |
| 4 | `"minHostApi": 4`; schema 5 game declarations with `contributes.games`; `contributes.commandRoots` for lazy command participation; typed `requires` | PE reference and stamp still require contract 5 |
| 5 | `"minHostApi": 5` (generated default); schema 5; signature v6; package format 2; data-only manifest/descriptor validation | PE reference and stamp require contract 5; only an exact v6 descriptor signature is accepted under pinned trust |

## Checked manifests

`scripts/check-compatibility-matrix.sh` validates every checked-in manifest under `samples/*/` and
`modules/*/`: exact schema 5, package format 2, `minHostApi` ≤ host contract, optional
`contractVersion` equal to it, accepted signature version if present, and only documented kind,
distribution, execution and platform tokens. Build artifacts are outputs, not declarations.
