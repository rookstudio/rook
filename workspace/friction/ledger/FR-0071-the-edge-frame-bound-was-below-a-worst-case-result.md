# FR-0071: The edge frame bound was below a worst-case result

- **Status:** fixed
- **Severity:** p2
- **Area:** tooling/daemon
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@0ac3bdf
- **Guard:** test: rook/tests/Re.Daemon.Tests/Protocol/FramingResilienceTests.cs
- **Guard:** test: rook/tests/Re.Daemon.Tests/Server/MalformedAndOversizeTests.cs
- **Source:** `src/Re.Daemon.Protocol/DaemonLimits.cs`; `src/Re.Daemon.Protocol/DaemonFrameCodec.cs`

## Symptom

The Rust edge capped a backend frame at 16 MiB. A legitimate command result near the core's 4 MiB
stdout cap can expand through its `payloadJson`/`dataJson` copies and JSON escaping past that, and
the edge turned success into `UNAVAILABLE`.

## Cause

The bound was chosen against an unescaped payload instead of the producer's documented caps and
the envelope's actual copies.

## Resolution

The frame bound is 64 MiB, matching the core's own client reader bound. It still refuses an
endless line; it is a finite bound, not an unbounded allocation.

## Prevention

`FramingResilienceTests::Event_control_and_reply_writers_enforce_exact_boundaries_before_writing`
and `Outcome_reply_carries_a_near_bound_terminal_result_and_refuses_an_over_bound_envelope` pin
exactly-at-limit acceptance and one-byte-over refusal;
`MalformedAndOversizeTests::Near_limit_terminal_result_roundtrips_within_the_outcome_envelope_headroom`
roundtrips a near-limit terminal result over the server. `DaemonLimits` publishes the finite frame
and outcome-reply bounds.
