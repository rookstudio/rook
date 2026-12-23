# Module manifest schema

Status: current · Owner: rook · Read next: [`module-sdk.md`](module-sdk.md)

[`../protocol/module.schema.json`](../protocol/module.schema.json) is the JSON Schema (draft 2020-12)
for `module.json`, mirroring `src/Re.Modules/ModuleManifest.cs` for exact schema 5 (package format 2,
signature version 6). The host reader remains authoritative: it also refuses duplicate ids,
self-dependencies, unknown kinds/execution modes and unsupported platform tokens, and verifies
signatures and assembly digests.

## Obtain the schema

```bash
rl module schema                                  # show embedded document
rl module schema --output module.schema.json      # exact bytes to a file
rl --json module schema                           # typed payload: versions, dialect, path, schema
```

`--output` writes byte-for-byte. The SDK ships it at `contentFiles/any/any/module.schema.json`;
`scripts/pack-sdk.sh` copies it to `artifacts/sdk-feed/module.schema.json`. The checked-in protocol
file is authoritative; `scripts/check-module-schema.sh` checks dialect, field set and acceptance of
checked-in sample manifests.

## Required and optional fields

Required: `schemaVersion`, `id`, `assembly`, `entry`. `schemaVersion` must be exactly 5. Omitted
fields keep defaults (`kind` extension, `distribution` bundled, `execution` in-process) unless
signature v6 requires explicit descriptor data.

| Field | Meaning |
|---|---|
| `id` | Stable module identity/order token, ≤64 characters |
| `assembly` | Entry assembly filename below the module directory |
| `entry` | Full `ILauncherModule` type name |
| `after` / `afterOptional` | Legacy hard / optional ordering dependencies |
| `requires` | Typed dependencies: `id`, optional semantic `range` (default `*`) and `optional` |
| `schemaVersion` | Required exact `5`; no legacy default |
| `packageFormat` | Optional, defaults to exact `2`; any other explicit value refused |
| `kind` | `game` or `extension`; default extension |
| `distribution` | `bundled` or `registry`; default bundled |
| `execution` | Only `in-process` (or absent/empty) |
| `version` | Module version, default `1.0.0` |
| `minHostApi` | Minimum host API, default 1 |
| `contractVersion` | Descriptive only; PE metadata is authoritative |
| `permissions` | Declared metadata, not a sandbox |
| `settings` | Deployment setting names the module may read |
| `platforms` | Supported OS; empty means all |
| `capabilities` | Lowercase `domain:name`; descriptive except guest `IAccountLaunchWorkflow` needs its account capability declared |
| `contributes` | Schema 5 game declarations (`id`, `name` plus optional `storeIds`, `executable`, `roots`, `tools`) and `commandRoots`; bound by signature v6 |
| `sha256` | Entry assembly digest, 64 hex chars |
| `signature`, `signatureAlgorithm`, `signatureVersion` | Admission signature; signed manifests use v6 |
| `files` | v6-covered files: path, SHA-256, integer byte size |

`requires[]` needs `id`; `range` uses the signed-index semantic grammar (exact, `*`, comparisons,
caret, tilde), `optional` defaults false. The loader normalizes `requires`, `after` and
`afterOptional` into one dependency list; ids are unique across all three and required deps must be
installed in range. An optional dep is ordered when present but never skips its dependent.

`contributes.commandRoots[]` names CLI roots the module joins lazily (e.g. `recipe`, `proton`,
`library`). The loader admits participating modules plus their dependency closure; one must register
the root as a command group. Roots may be shared for one surface (library aggregator). Duplicates,
malformed roots, overlap with `contributes.games[].roots` and narrowed platform roots are refused.

Pinned trust requires signature v6; versions 1–5 and legacy text payloads are refused. v6 is the
domain-separated (`rook.module.descriptor.v6`) canonical JSON emitted by `ModuleDescriptorCanonical`
(`src/Re.Modules/CanonicalModuleDescriptor.cs`, linked into `tools/Re.ContractGen`). It binds
publisher, identity, version, entry digest, min host API, package format 2, all declarations, targets,
schema refs/digests, routes, exports/imports/scopes, limits and every covered file path, size and
SHA-256 in deterministic order. `scripts/sign-module.sh --v6` and `scripts/check-module-signing.sh`
use the same emitter via `Re.ContractGen signing-payload`. Digests normalize to lowercase; store ids
use `[A-Za-z0-9][A-Za-z0-9._-]{0,31}`; duplicate store ids are refused.
