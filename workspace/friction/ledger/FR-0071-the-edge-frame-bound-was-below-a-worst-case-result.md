# FR-0071: The edge frame bound was below a worst-case result

- **Status:** fixed
- **Severity:** p2
- **Area:** tooling/daemon
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@0ac3bdf
- **Guard:** test: rook/daemon/src/tests.rs
- **Source:** `daemon/src/backend.rs`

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

`a_frame_at_the_producer_cap_with_worst_case_escaping_is_accepted` feeds 24 MiB of worst-case
escaped `<` and fails against the old 16 MiB value; the boundary test pins exactly-at-limit
acceptance and one-byte-over refusal.
