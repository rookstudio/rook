# FR-0106: Verified download primitive cannot express a blob manifest protocol

- **Status:** open
- **Severity:** p2
- **Area:** game/ss14
- **Found:** 2026-12-13
- **Source:** `rook-games/games/ss14/src/Re.Eco.SS14/SS14ContentStore.cs`; `rook-games/games/ss14/src/Re.Eco.SS14/SS14ContentManifest.cs`; `rook/src/Re.GameKit`

## Symptom

SS14's content transfer cannot reuse the shared verified-download path. It has to read a
`Robust Content Manifest 1` stream, verify each entry by Blake2b-256, negotiate the
`X-Robust-Download-Protocol: 1` header, POST a batch of blob indexes and split a length-prefixed
response into hash-addressed rows. The shared fetcher speaks SHA-family digests and a single
destination file, so the module owns resume, verification and the blob store itself.

## Cause

The platform's verified-download primitive is shaped around one file and one SHA digest. A
content-addressed store is a different object: many blobs, a manifest that names them, a batch
transfer protocol that the server drives, and a digest the platform does not compute. Games with
mods, packs and fork content keep re-growing the same cache because the seam cannot express it.

## Next

Add a digest delegate (at least Blake2b-256) and a blob-store seam to the verified download
primitive: the caller supplies the expected digest per blob and a destination sink keyed by that
digest, while the platform keeps the bounded read, retry and partial-file rules. Migrate SS14 and
one mod-based game, then delete their private resume/verify copies.
