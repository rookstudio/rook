# FR-0072: A slow watcher held an unbounded event backlog
- **Status:** fixed · **Severity:** p2 · **Area:** tooling/daemon · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** test: rook/tests/Re.Daemon.Tests/Server/ConcurrencyAndBackpressureTests.cs
- **Guard:** test: rook/tests/Re.Daemon.Tests/Client/StreamTests.cs
- **Commit:** rook@0ac3bdf
- **Source:** `src/Re.Daemon/DaemonConnectionSession.cs`; `src/Re.Daemon.Client/DaemonStreams.cs`; `src/Re.Daemon.Protocol/DaemonLimits.cs`
- **Symptom:** A watcher that subscribed and stopped reading left an unbounded channel in the hub. Every event, including multi-megabyte result frames, was retained; one slow client could exhaust the daemon.
- **Cause:** Live fan-out used `Channel.CreateUnbounded` with no consumer-side limit.
- **Resolution:** Filtered and unfiltered watchers, and kernel attach readers, now use a bounded drop-oldest queue (256 frames by default). The newest frames and the terminal frame survive; every published frame still consumes a sequence…
- **Prevention:** `ConcurrencyAndBackpressureTests` stalls operation and state watchers and requires bounded per-stream queues to overflow with a typed resync error without blocking the producer…
