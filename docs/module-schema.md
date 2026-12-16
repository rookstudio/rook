# Module manifest schema

Status: current · Owner: rook · Read next: [`module-sdk.md`](module-sdk.md)

[`../protocol/module.schema.json`](../protocol/module.schema.json) is the JSON Schema (draft
2020-12) for a module's `module.json`. It mirrors `src/Re.Modules/ModuleManifest.cs` for manifest
schema versions 1 through 4, so an editor, an agent or a registry can validate a manifest before
the launcher reads it.

The schema is a pre-flight check. The host reader remains authoritative: it also refuses duplicate
ids, self-dependencies, unknown kinds, unknown execution modes and unsupported platform tokens, and
it verifies signatures and assembly digests.

## Obtain the schema

```bash
rl module schema                                  # show the embedded document
rl module schema --output module.schema.json      # write the exact bytes to a file
rl --json module schema                           # typed payload: versions, dialect, path, schema
```

`--output` writes the document byte-for-byte; use it for editors and pipes because the plain
terminal surface adds a route header. The SDK package also ships it at
`contentFiles/any/any/module.schema.json`, and `scripts/pack-sdk.sh` copies it to
`artifacts/sdk-feed/module.schema.json`. The source of truth is the checked-in protocol file;
`scripts/check-module-schema.sh` fails when it is absent, misdeclares the dialect or field set, or
stops accepting the checked-in sample manifests.

## Required and optional fields

Only `id`, `assembly` and `entry` are required. Every other field is optional and keeps the default
documented in the schema description. Schema-1 manifests therefore stay valid: `schemaVersion`
missing means 1, `kind` missing means an extension, `distribution` missing means bundled and
`execution` missing or empty means in-process.

| Field | Meaning |
|---|---|
| `id` | Stable module identity and ordering token, at most 64 characters. |
| `assembly` | Entry assembly file name below the module directory. |
| `entry` | Full `ILauncherModule` type name in that assembly. |
| `after` | Legacy hard ordering dependencies; each id must already be installed. |
| `afterOptional` | Schema 2+. Legacy ordering hints; an absent id is ignored. |
| `requires` | Schema 4. Typed dependencies: `id`, optional semantic `range` (default `*`) and `optional`. |
| `schemaVersion` | 1 through 4; defaults to 1. |
| `packageFormat` | Package envelope format; format `2` is accepted and emitted by updated packers, any other explicit value is refused. |
| `kind` | `game` or `extension`; defaults to extension. |
| `distribution` | `bundled` or `registry`; defaults to bundled. |
| `execution` | `in-process` or `isolated`; defaults to in-process. |
| `version` | Module version string, default `1.0.0`. |
| `minHostApi` | Minimum host API, default 1. |
| `contractVersion` | Descriptive claim only; PE metadata is authoritative. |
| `permissions` | Declared permissions; admission metadata, not a sandbox. |
| `settings` | Deployment setting names the module may read. |
| `platforms` | Supported operating systems; empty means all. |
| `capabilities` | Lowercase `domain:name` names; descriptive only. |
| `contributes` | Schema 3. Games a surface can show without loading the assembly, and `commandRoots` for lazy composition. |
| `sha256` | Entry assembly digest, 64 hexadecimal characters. |
| `signature`, `signatureAlgorithm`, `signatureVersion` | Admission signature and the canonical text it covers. |
| `files` | Files covered by signature version 2, 3, 4 or 5, each with its SHA-256. |

`requires[]` entries require `id`; `range` is a semantic version range using the same grammar as
the signed index (exact, `*`, comparisons, caret and tilde), and `optional` defaults to false. The
loader normalizes `requires`, `after` and `afterOptional` into one dependency list: ids must be
unique across all three, and a required dependency must be installed inside its range. An optional
dependency is ordered when present but never skips its dependent.

`contributes.games[]` entries require `id` and `name`; `storeIds`, `executable`, `roots` and
`tools` are optional and bounded exactly as the host validates them. A game `roots` entry names a
CLI command root owned by that game.

`contributes.commandRoots[]` names CLI command roots the module participates in for lazy
composition (for example `recipe`, `proton`, `library`). The loader admits every participating
module plus its manifest dependency closure; one admitted module must still register the root as a
command group. A root may be shared by several modules when they form one surface (the library
aggregator). Duplicate or malformed roots are refused, a root cannot also appear in
`contributes.games[].roots`, and platform command roots are never narrowed. Signed manifests must
use signature version 3 or later, which binds `contributes.commandRoots`.

Pinned trust requires signature version 4: versions 1-3 do not bind the normalized dependency
graph, so a signature could be carried over to a different `requires` range. A manifest that
declares `platforms` requires signature version 5, which also binds the sorted platform list.
Signature version 6 is the Stage 3 canonical JSON payload: a domain-separated
`rook.module.descriptor.v6` document binding the static descriptor, package format, declarations,
dependency graph, command roots, games and sorted file digests; packed modules emit version 6 and
`scripts/sign-module.sh --v6` signs module directories with the same payload, while the pre-cut
host still accepts earlier versions until the coordinated Stage 3 cut refuses them.
