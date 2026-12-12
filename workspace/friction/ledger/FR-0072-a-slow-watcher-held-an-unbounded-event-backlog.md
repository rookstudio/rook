# FR-0072: A slow watcher held an unbounded event backlog

- **Status:** fixed
- **Severity:** p2
- **Area:** tooling/daemon
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@0ac3bdf
- **Guard:** test: rook/tests/Re.Application.Tests/OperationEventHubTests.cs
- **Guard:** test: rook/tests/Re.Application.Tests/OperationSessionHostTests.cs
- **Source:** `src/Re.Application/Operations/OperationEventHub.cs`; `OperationSession.cs`

## Symptom

A watcher that subscribed and stopped reading left an unbounded channel in the hub. Every event,
including multi-megabyte result frames, was retained; one slow client could exhaust the daemon.
The kernel `attach` path had the same shape.

## Cause

Live fan-out used `Channel.CreateUnbounded` with no consumer-side limit.

## Resolution

Filtered and unfiltered watchers, and kernel attach readers, now use a bounded drop-oldest queue
(256 frames by default). The newest frames and the terminal frame survive; every published frame
still consumes a sequence, so a late reader sees a detectable gap instead of a stale prefix.

## Prevention

The hub and session tests stall a reader, publish far more than the bound, and require the queue
count to stay at the limit, replay to stay contiguous, the live tail to be the newest window, the
terminal frame to survive, and adjacent sequences to show a gap. A dispose-while-publishing test
bounds the lock/reader interaction.
