# FR-0108: Published checksums are verified but not authenticated

- **Status:** open
- **Severity:** p1
- **Area:** sdk/artifacts
- **Found:** 2026-12-13
- **Source:** `rook-games/games/sunrise/src/Re.Eco.Sunrise/SunriseInstaller.cs` (checksum fetch); `rook/src/Re.GameKit/ContentFetcher.cs` (digest only); https://playsunrise.net/docs/install (signed release checksums)

## Symptom

The Sunrise installer fetches `SHA256SUMS` and verifies the game archive's digest through
`ContentFetcher`, but both the digest and the bytes arrive over the same unauthenticated GitHub
channel. Sunrise also publishes `SHA256SUMS.sig` and `SHA256SUMS.v2.sig`; the module downloads
neither, so a tampered release and a tampered checksum file pass together. The same hole exists for
every direct-download game that trusts a checksum file fetched beside the artifact.

## Cause

`ContentFetcher` models provider digests only. There is no signed-manifest or attestation verifier
in `Re.GameKit`, so a game cannot bind a published digest to a signing identity even when the
provider publishes one.

## Next

Add a signed-manifest verifier to `Re.GameKit` (minisign for Sunrise-style `SHA256SUMS.sig`, then a
Sigstore attestation seam for registry packages) and make a game's installer pass the verified
digest instead of a same-channel checksum. Until then the Sunrise module must keep saying the
digest is checked, not authenticated.
