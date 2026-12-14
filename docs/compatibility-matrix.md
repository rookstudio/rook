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
| Host module API (`ModuleContract.Version`) | `4` <!-- check: module.contract=4 --> |
| Contract assembly (`ModuleAbi.ContractAssembly`) | `Re.Module.Contracts` <!-- check: module.contract-assembly=Re.Module.Contracts --> |
| Assembly contract stamp (`LauncherModuleContractAttribute`) | `LauncherModuleContract` <!-- check: module.contract-stamp=LauncherModuleContract --> |
| Manifest file (`ModuleManifest.FileName`) | `module.json` <!-- check: manifest.file=module.json --> |
| Manifest schema, current (`ModuleManifest.CurrentSchemaVersion`) | `4` <!-- check: manifest.schema.current=4 --> |
| Manifest schema, minimum accepted (`ModuleManifest.MinimumSchemaVersion`) | `1` <!-- check: manifest.schema.minimum=1 --> |
| `minHostApi` default (`ModuleManifest.MinHostApi`) | `1` <!-- check: manifest.minhostapi.default=1 --> |
| Generated module `minHostApi` (`ModuleTemplate.MinimumHostApi`) | `4` <!-- check: template.minimum-host-api=4 --> |
| SDK package line (`ModuleTemplate.DefaultContractsVersion`) | `0.1.0-pre` <!-- check: sdk.package-line=0.1.0-pre --> |
| Signature version, entry assembly only (`ModuleSignaturePayload.EntryOnlyVersion`) | `1` <!-- check: signature.entry-only=1 --> |
| Signature version, all files (`ModuleSignaturePayload.AllFilesVersion`) | `2` <!-- check: signature.all-files=2 --> |
| Signature version, manifest and files (`ModuleSignaturePayload.ManifestAndFilesVersion`) | `3` <!-- check: signature.manifest-and-files=3 --> |
| Signature version, dependency graph (`ModuleSignaturePayload.DependencyGraphVersion`) | `4` <!-- check: signature.dependency-graph=4 --> |
| Signature version, platforms (`ModuleSignaturePayload.PlatformsVersion`) | `5` <!-- check: signature.platforms=5 --> |
| Execution modes (`ModuleExecution`) | `in-process`, `isolated` <!-- check: execution.modes=in-process,isolated --> |
| Distributions (`ModuleDistributions`) | `bundled`, `registry` <!-- check: distribution.values=bundled,registry --> |
| Module kinds (`ModuleKinds`) | `game`, `extension` <!-- check: kind.tokens=game,extension --> |
| Platform tokens (`ModulePlatforms`) | `linux`, `windows`, `macos`, `freebsd`, `android`, `ios` <!-- check: platform.tokens=linux,windows,macos,freebsd,android,ios --> |
| Trust modes (`ModuleTrustMode`) | `permissive`, `pinned` <!-- check: trust.modes=permissive,pinned --> |

An absent `minHostApi` reads as the default in the table; an absent `schemaVersion` reads as the
minimum schema; an absent `kind` reads as an extension; an absent `distribution` reads as bundled;
an absent `execution` reads as in-process. The host accepts `1 <= minHostApi <= ModuleContract.Version`
and manifest schemas `ModuleManifest.MinimumSchemaVersion` through `ModuleManifest.CurrentSchemaVersion`.

## What a module must declare per host API

`minHostApi` records the minimum host API a module needs. It is not a negotiation: the loader still
reads the `Re.Module.Contracts` reference from the assembly's PE metadata before loading it, and the
post-load `LauncherModuleContractAttribute` stamp must equal the host contract. A module built
against another contract is refused before any of its types run.

| Declared `minHostApi` | What the module declares | Admission |
|---|---|---|
| 1 | `minHostApi` may be omitted (the default in the table above); any supported schema; no catalog entry is required | The PE reference and stamp still require the current contract |
| 2 | `"minHostApi": 2`; `afterOptional` requires schema 2 or newer | The PE reference and stamp still require the current contract |
| 3 | `"minHostApi": 3`; schema 4 for a game, with `contributes.games`; typed `requires`; signature version 4 under pinned trust | The PE reference and stamp still require the current contract |
| 4 | `"minHostApi": 4` (generated default); schema 4 for a game, with `contributes.games`; `contributes.commandRoots` for lazy command participation; typed `requires`; signature version 4 under pinned trust | The PE reference and stamp still require the current contract |

## Checked manifests

`scripts/check-compatibility-matrix.sh` validates every checked-in manifest below `samples/*/` and
`modules/*/` against this page: schema inside the accepted range, `minHostApi` at or below the host
contract, an optional `contractVersion` equal to it, and only the documented kind, distribution,
execution and platform tokens. Build artifacts are not checked; they are outputs, not declarations.
