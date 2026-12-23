# FR-0068: Concurrent daemon starts recovered before either owned the endpoint
- **Status:** fixed · **Severity:** p1 · **Area:** tooling/daemon · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Daemon.Tests/Protocol/EndpointPrimitivesTests.cs
- **Guard:** test: rook/tests/Re.Daemon.Tests/Server/EndpointAndLifecycleTests.cs
- **Commit:** rook@718e988
- **Source:** `src/Re.Cli.App/Program.cs`; `src/Re.Daemon.Protocol/DaemonLockFile.cs`; `src/Re.Daemon/DaemonProcess.cs`
- **Symptom:** Two `rl daemon start` processes could both pass the liveness probe and run crash recovery. The loser consumed the shared in-flight rows and seeded its own host, then failed the socket bind and exited…
- **Cause:** Recovery ran before any process owned the daemon endpoint. The bind was the only election, and it happened after the destructive step.
- **Resolution:** A non-blocking startup lease beside the socket is acquired before recovery and held for the process lifetime. Only the lease holder runs recovery and binds; a second start fails with the lease message before touching the ledger.
- **Prevention:** `EndpointPrimitivesTests::Startup_lock_is_exclusive_until_disposed` holds one lease, requires the second acquisition to fail and a third to succeed after release.
