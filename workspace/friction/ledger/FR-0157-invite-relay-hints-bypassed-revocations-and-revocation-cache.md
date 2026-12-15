# FR-0157: Invite relay hints bypassed revocations and revocation cache accepted rollback

- **Status:** fixed
- **Severity:** p1
- **Area:** module/netplay
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook-modules/tests/Re.Module.Netplay.Tests/NetplayRelayRevocationsTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Netplay.Tests/NetplayRelayDirectoryTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/modules/Re.Module.Netplay/NetplayRelayDirectory.cs`

## Symptom

When no directory was configured, relay resolution returned invite relay hints before loading the
configured revocation feed, so a revoked relay could still be used through a join code. With a
directory present, revocation matching compared raw URL strings, so a canonical equivalent
(different case, default port or empty path) bypassed the revocation. The revocation fetcher had
no monotonic floor: a signed older revocation document or rolled-back cache could replace a newer
one. URLs containing whitespace or control characters were accepted.

## Cause

The resolver had an early hint-only return before revocation loading; revocation filtering used
ordinal string equality; the revocation cache stored only the document without its `issuedAt`
watermark.

## Resolution

Revocations are now loaded and verified before every hint fallback, and an invalid or untrusted
revocation source fails closed with no relays instead of falling through to hints; explicit
`--relay`/`ROOK_NET_RELAY` still bypass directory work. Filtering compares canonical URLs while
preserving the original URL strings.
`NetplayRelayRevocations` carries `issuedAt`, and `NetplayRevocationsFetcher` persists a sibling
`.watermark`, refusing older fetched or cached documents and advancing the floor only on accepted
newer documents. Raw relay URLs reject whitespace and control characters.

## Prevention

`NetplayRelayRevocationsTests` covers hint-only filtering, revoked-hint fallback, invalid sources,
canonical matching, original URL preservation, watermark advance and rollback refusal;
`NetplayRelayDirectoryTests` covers whitespace/control URL refusal and canonical parsing. The
modules gate runs both suites.
