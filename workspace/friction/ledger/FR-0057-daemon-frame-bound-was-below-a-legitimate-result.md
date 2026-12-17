# FR-0057: Daemon frame bound was below a legitimate result

- **Status:** fixed
- **Severity:** p2
- **Area:** tooling/daemon
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Daemon.Tests/Protocol/FramingResilienceTests.cs
- **Guard:** test: rook/tests/Re.Daemon.Tests/Server/MalformedAndOversizeTests.cs
- **Commit:** rook@f51d778
- **Source:** `src/Re.Daemon.Protocol/DaemonFrameCodec.cs`; `src/Re.Daemon.Protocol/DaemonLimits.cs`

## Symptom

A large but valid `--json` result made the Rust edge reject the core's newline frame as oversized.
`RunCommand` surfaced `UNAVAILABLE`, and `WatchEvents` replayed the same unreadable result frame
from history on every attempt.

## Cause

The edge capped a backend line at 1 MiB while the core retains up to 4 MiB of stdout and copies the
same object into `payloadJson` and `dataJson`; JSON escaping can roughly double that again. The cap
was chosen for denial-of-service protection without checking the producer's documented maximum.

## Resolution

The edge frame bound is 16 MiB, enough for the core's maximum result plus escaping and metadata.
It remains a finite one-line bound, so an endless backend line is still refused.

## Prevention

`FramingResilienceTests::Outcome_reply_carries_a_near_bound_terminal_result_and_refuses_an_over_bound_envelope`
and `MalformedAndOversizeTests::Near_limit_terminal_result_roundtrips_within_the_outcome_envelope_headroom`
pin the typed protocol's outcome-reply headroom (`DaemonLimits.MaxOperationOutcomeReplyBytes`) and the
codec's at-boundary acceptance and one-byte-over refusal.
