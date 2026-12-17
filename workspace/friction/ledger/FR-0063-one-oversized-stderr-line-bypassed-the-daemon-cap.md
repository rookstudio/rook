# FR-0063: One oversized stderr line bypassed the daemon output cap

- **Status:** fixed
- **Severity:** p1
- **Area:** tooling/daemon
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@718e988
- **Guard:** test: rook/tests/Re.Daemon.Tests/Server/ConcurrencyAndBackpressureTests.cs
- **Guard:** test: rook/tests/Re.Daemon.Tests/Protocol/HandshakeAndCodesTests.cs
- **Source:** `src/Re.Application/Api/OperationCoordinator.cs`; `src/Re.Daemon.Protocol/DaemonLimits.cs`

## Symptom

A command that wrote one multi-gigabyte stderr line without a newline made the daemon materialize
the whole line in `StreamReader.ReadLineAsync`, then parse and retain it. The byte cap only ran
after the allocation, so the sole daemon process could be killed with every live operation.

## Cause

The output cap was a retention policy, not a read policy. `ReadLineAsync` has no per-line bound.

## Resolution

Stderr is read as bytes through a fixed line buffer. A line is truncated at the stderr cap and the
rest is discarded until the newline; no unbounded string is ever created. The existing byte tail
keeps the newest lines.

## Prevention

`OperationCoordinator.Log` bounds every redacted log line with `BoundUtf8(..., MaxLogLineUtf8Bytes)`
(16 KiB). `ConcurrencyAndBackpressureTests::Stalled_operation_watcher_overflows_with_resync_error_without_blocking_producer`
requires emitted log events to stay within `DaemonLimits.MaxLogLineUtf8Bytes`, and
`HandshakeAndCodesTests::Limits_match_the_documented_bounds_and_per_kind_payload_ceilings` pins the
limit.
