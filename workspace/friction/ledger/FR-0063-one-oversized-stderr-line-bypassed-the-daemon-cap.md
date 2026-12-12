# FR-0063: One oversized stderr line bypassed the daemon output cap

- **Status:** fixed
- **Severity:** p1
- **Area:** tooling/daemon
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@718e988
- **Guard:** test: rook/tests/Re.Application.Tests/DaemonCommandTests.cs
- **Source:** `src/Re.Application/Operations/CommandSessionHost.cs`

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

`An_oversized_stderr_line_is_truncated_before_decode` feeds a 200 KB line through a 64-byte bound
and requires exactly one truncated line followed by the next line.
