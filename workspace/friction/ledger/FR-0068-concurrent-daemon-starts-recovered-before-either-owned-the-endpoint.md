# FR-0068: Concurrent daemon starts recovered before either owned the endpoint

- **Status:** fixed
- **Severity:** p1
- **Area:** tooling/daemon
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@718e988
- **Guard:** test: rook/tests/Re.Daemon.Tests/Protocol/EndpointPrimitivesTests.cs
- **Guard:** test: rook/tests/Re.Daemon.Tests/Server/EndpointAndLifecycleTests.cs
- **Source:** `src/Re.Cli.App/Program.cs`; `src/Re.Daemon.Protocol/DaemonLockFile.cs`; `src/Re.Daemon/DaemonProcess.cs`

## Symptom

Two `rl daemon start` processes could both pass the liveness probe and run crash recovery. The
loser consumed the shared in-flight rows and seeded its own host, then failed the socket bind and
exited; the winner started with no rows to recover and listed nothing.

## Cause

Recovery ran before any process owned the daemon endpoint. The bind was the only election, and it
happened after the destructive step.

## Resolution

A non-blocking startup lease beside the socket is acquired before recovery and held for the
process lifetime. Only the lease holder runs recovery and binds; a second start fails with the
lease message before touching the ledger. The OS releases the lease on a crash, so a stale lock
file does not block the next start.

## Prevention

`EndpointPrimitivesTests::Startup_lock_is_exclusive_until_disposed` holds one lease, requires the
second acquisition to fail and a third to succeed after release. `EndpointAndLifecycleTests` proves a
second server or live endpoint refuses before recovery and leaves the in-flight row untouched
(`Startup_refuses_a_live_pid_or_endpoint_without_touching_recovery_or_rows`,
`Second_server_against_a_live_daemon_refuses_and_does_not_recover_rows`).
