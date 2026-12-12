# FR-0069: Daemon handshake and request lines were unbounded

- **Status:** fixed
- **Severity:** p2
- **Area:** tooling/daemon
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Commit:** rook@eb62b73
- **Guard:** test: rook/tests/Re.Application.Tests/DaemonSocketTests.cs
- **Source:** `src/Re.Application/Operations/DaemonServer.cs`; `src/Re.Application/Operations/DaemonProtocol.cs`

## Symptom

Any local process that could reach the endpoint could connect and send a token or request line
without a newline. `StreamReader.ReadLineAsync` buffered it without bound, and a client that
connected and sent nothing kept the handler task alive forever.

## Cause

The transport treated newline framing as a trust boundary but never bounded the line or the
handshake. The Rust edge has always bounded its frame; the core listener did not.

## Resolution

A bounded text reader keeps an 8 KiB read-ahead buffer, caps a line at four million characters
before decoding, and preserves the bytes after the newline for the next read. The token and
request must arrive within a ten-second handshake deadline; after that the connection closes while
the operation, if any, keeps running.

## Prevention

`Bounded_reader_refuses_an_oversized_line` requires the refusal before the string grows, and
`Bounded_reader_preserves_lines_after_the_first` proves the read-ahead does not swallow the next
request.
