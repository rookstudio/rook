# FR-0141: Revocation cache accepted a signed rollback

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/trust
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/ModuleRevocationFeedTests.cs
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/src/Re.Modules/ModuleRevocation.cs`

## Symptom

After the fifteen-minute cache freshness window, a mirror serving an older still-unexpired signed
`revocations.json` replaced the newer cache. Replacing the cache file with an older signed list
also passed verification because only expiry and offline grace were checked.

## Cause

`ModuleRevocationFeed` verified the signature and freshness but kept no high-water mark. Every
successful fetch overwrote the cache and every cached document was accepted without comparing its
`issuedAt` to the newest previously accepted list.

## Resolution

The feed stores the newest accepted `issuedAt` in `revocations.watermark` beside the cache. A
candidate feed or cache older than that watermark is refused; an older network response keeps the
newer cache with a warning, and with no usable cache it refuses the replay. A missing cache cannot
be repopulated by replaying an older signed document.

## Prevention

`ModuleRevocationFeedTests` covers an older signed feed against a stale newer cache, replay after
cache deletion, and a rolled-back cache file against the watermark; `rook/gate.sh` runs them.
