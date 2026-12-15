# FR-0160: Netplay invite v2 and sidecar accepted malformed ports, tokens and prefixes

- **Status:** fixed
- **Severity:** p1
- **Area:** module/netplay
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook-modules/tests/Re.Module.Netplay.Tests/PartyCodecTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Netplay.Tests/PartySessionTests.cs
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-modules/modules/Re.Module.Netplay/PartyInvite.cs`

## Symptom

Invite v2 accepted a TCP+UDP invite whose UDP port was invalid or paired with a TCP-only flow, and
accepted control characters in session and game ids. The Rust sidecar accepted empty guest
prefixes, treated a UDP-only `ROOKNET1` offer as valid before admission, compared control tokens
non-constant-time, did not bound token validation consistently and could lose a half-close copy
error when another direction completed first. Invite-source liveness also published a host session
whose sidecar process had exited.

## Cause

Invite decoding validated port presence but not the protocol-specific port semantics or string
printability; the Rust connection setup validated version and ports on separate paths and ignored
copy errors on one half-close; the party invite source did not consult the process-session ledger.

## Resolution

Invite v2 refuses `tcp` with a UDP port, requires a valid UDP port for `udp` and `tcp+udp`, and
rejects control characters in ids. The sidecar validates tokens and rejects empty prefixes, refuses
UDP-only v1 offers before admission, uses constant-time token comparison, bounds token input and
propagates copy errors through half-close. `NetplayPartyInviteSource` checks the recorded process
session with `IProcessSessions` before publishing an invite.

## Prevention

`PartyCodecTests` covers invalid v2 port combinations and control characters; `PartySessionTests`
covers token limits, UDP-only v1 refusal, empty prefixes, constant-time comparison and half-close
error propagation, plus dead/live invite-source cases. The Rust suite runs in the modules gate.
