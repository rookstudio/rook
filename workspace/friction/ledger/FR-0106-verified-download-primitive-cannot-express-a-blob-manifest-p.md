# FR-0106: Verified download primitive cannot express a blob manifest protocol

- **Status:** fixed
- **Severity:** p2
- **Area:** game/ss14
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentBlobTransferTests.cs
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentHashingTests.cs
- **Guard:** test: rook/tests/Re.GameKit.Tests/ContentFetcherDigestTests.cs
- **Guard:** test: rook-games/games/ss14/tests/Re.Eco.SS14.Tests/SS14ContentTests.cs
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

## Resolution

`ContentDigests`/`ContentHashes` now provide pluggable digests including Blake2b-256, MD5 and
xxHash3 alongside the SHA family, and `ContentRequest`/`ObservedContentRequest` accept a
`DigestFactory` delegate through `ContentFetcher` and its cache/observed-sidecar paths.
`ContentBlobSpec`, `IContentBlobSink`, `ContentBlobWriter` and `ContentBlobTransfer.CopyAsync` add
the blob-store seam: the caller keys a sink by algorithm and checksum, while the platform owns
bounded 128 KiB streaming, the 512 MiB default limit, expected-size checks, constant-time digest
verification, commit/discard ordering and skipping already-present blobs. SS14 implements
`SS14ContentBlobSink` over its existing SQLite content database, hashes manifest/blobs through the
shared Blake2b-256 digest, and its content protocol now uses `ContentBlobTransfer` instead of
private resume/verify copies; the old private `SS14Hashes` helper is gone.

## Prevention

`ContentBlobTransferTests` covers commit, already-present skip, checksum mismatch discard, size
bounds, early dispose and sink failures; `ContentHashingTests` and `ContentFetcherDigestTests`
cover Blake2b-256 and custom digest delegates across fresh and observed caches; `SS14ContentTests`
covers manifest/blob deduplication, Blake2b mismatch discard, frame bounds, retry after a partial
download and blob-row reuse.
