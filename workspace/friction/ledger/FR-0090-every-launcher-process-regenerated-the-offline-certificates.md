# FR-0090: Every launcher process regenerated the offline certificates

- **Status:** fixed
- **Severity:** p1
- **Area:** game/hytale-offline
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook-games/unofficial/hytale-offline/tests/Re.Module.HytaleOffline.Tests/HytaleOfflineCertificatesTests.cs
- **Source:** `rook-games/unofficial/hytale-offline/modules/Re.Module.HytaleOffline/HytaleOfflineCertificates.cs`

## Symptom

An out-of-process offline node could answer `curl -k https://127.0.0.1:18443/health` while
`hytale-offline node status` reported `not answering`, and every status read rotated the CA,
server PFX and Java trust store under the live node.

## Cause

`HytaleOfflineCertificates.Valid()` read the CA with
`X509Certificate2.CreateFromPemFile(CaPemPath)`. On .NET 10 that overload expects the PEM content to
include a private key; a certificate-only PEM throws `CryptographicException`. The catch treated
every load failure as "invalid material" and regenerated the whole set. Existing tests constructed
the certificate object once per root, so they never compared a second process's certificate with
the first.

## Resolution

The validator now loads the public CA with `X509CertificateLoader.LoadCertificateFromFile`, which
does not require a private key. A second construction over the same data root reuses the existing
CA, server certificate and trust store; the node control client can pin the server thumbprint
across processes.

## Prevention

`HytaleOfflineCertificatesTests.ReusesMatchingCertificateMaterialAcrossProcessLifetimes` constructs
the certificates twice and requires the same server thumbprint. The package smoke starts
`hytale-offline node run`, reads status from a second process, and stops through the control secret;
the full offline suite must stay green.
