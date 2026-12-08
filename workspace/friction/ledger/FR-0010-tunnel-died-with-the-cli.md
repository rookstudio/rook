# FR-0010: The netplay tunnel lived and died with the CLI

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/netplay
- **Found:** 2026-12-06
- **Fixed:** 2026-12-07
- **Guard:** test: rook-modules/tests/Re.Module.Netplay.Tests/NetplayOperationsTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Netplay.Tests/PartySessionTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/SessionCommandsTests.cs
- **Commit:** rook@ff7d065
- **Commit:** rook-modules@819d754
- **Commit:** rook-core@99b50cd
- **Source:** netplay pass, 2026-12-06; no public issue

## Symptom

A party tunnel was owned by the `rl` process that opened it. Closing the CLI killed the session, a
later command could not reattach, and the desktop had no state to reconnect to.

## Cause

The session was process-local; there was no supervisor-owned handle that outlived the command that
created it.

## Resolution

The daemon owns netplay sessions, accepts guests, forwards UDP and exposes reconnect state to the
desktop. Durable managed process sessions moved into the kernel contracts so a later process can
observe and stop them.

## Prevention

`PartySessionTests` covers the daemon sidecar's survival and teardown; `NetplayOperationsTests`
asserts that a failed or cancelled join stops the sidecar session; `SessionCommandsTests` asserts
that stopping a session stops the matching process and finishes its play record. The shared
process-session contract is `FR-0004`; this entry covers the netplay boundary.
