# FR-0215: A completed transfer could appear to fail after 30 seconds
- **Status:** fixed · **Severity:** p2 · **Area:** launcher/desktop · **Found:** 2026-12-24 · **Fixed:** 2026-12-24
- **Guard:** test: rook/tests/Re.Daemon.Tests/Client/MultiplexingAndCancellationTests.cs
- **Source:** `rook/src/Re.Daemon.Client/DaemonClient.cs`
- **Symptom:** A first-time catalog install timed out in the UI while the daemon was still installing game assets.
- **Cause:** Private surface exchanges return their final result inline. Abandoning the reply at the unary deadline does not roll back the write.
- **Resolution:** For submitted network writes wait for the terminal reply or caller cancellation without retrying the mutation. Keep the normal deadline for reads.
- **Prevention:** Hold the write reply past a concurrent read timeout, then require the original result on the same connection.
