# FR-0012: Windows was a second-class host

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/desktop
- **Found:** 2026-12-06
- **Fixed:** 2026-12-06
- **Guard:** test: rook/tests/Re.Daemon.Tests/Server/EndpointAndLifecycleTests.cs
- **Guard:** gate: rook/.github/workflows/windows.yml
- **Commit:** rook@e8b024b
- **Commit:** rook@1b96517
- **Commit:** rook@bc8f8a8
- **Source:** Windows daemon and netplay pass, 2026-12-06; no public issue

## Symptom

The Windows slice only looked done. The native daemon did not compile, the daemon and netplay were unusable,
the desktop build was absent from CI, and cancellation and sidecar teardown tests were
platform-specific. The netplay sidecar had no Windows start/stop lifecycle, and paths assumed XDG.

## Cause

The host transport, path model and sidecar lifecycle assumed Unix; a stub daemon start masked the
missing endpoint.

## Resolution

A native Windows loopback TCP endpoint with a per-run token sits beside the Unix socket; the daemon
starts detached, paths are cross-platform, and the sidecar has an explicit lifecycle. The desktop
builds on Windows, and the daemon endpoint and detached start/stop are smoked there.

## Prevention

`EndpointAndLifecycleTests` exercises the typed endpoint contract, including the Windows loopback
record over TCP; the `windows` workflow builds and smokes the Windows CLI and desktop bundle. The
netplay sidecar's cancellation and teardown tests live in the module suite; a Windows UDP smoke is not
in this workflow yet.
