# FR-0108: Published checksums are verified but not authenticated

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/artifacts
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook-games/games/sunrise/tests/Re.Eco.Sunrise.Tests/SunriseInstallerTests.cs
- **Guard:** gate: rook-games/gate.sh
- **Source:** `rook-games/games/sunrise/src/Re.Eco.Sunrise/SunriseInstaller.cs`; `rook/src/Re.GameKit/SignedManifest.cs`; https://playsunrise.net/docs/install (signed release checksums)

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

## Resolution

`Re.GameKit.SignedManifestVerifier` verifies the detached Ed25519 signature over a published
checksum manifest before parsing it. `SunriseInstaller` pins Sunrise's release key, verifies
`SHA256SUMS.sig` or `SHA256SUMS.v2.sig` over the exact checksum bytes, and only then trusts the
archive digest; a missing or invalid signature refuses the install.

## Prevention

`SunriseInstallerTests` covers valid signed checksums, tampered checksum bytes, missing signatures
and malformed signatures, and the module fixture exercises the same path through the command
surface. `rook-games/gate.sh` runs both suites.
