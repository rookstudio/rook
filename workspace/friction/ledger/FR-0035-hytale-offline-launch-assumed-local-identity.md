# FR-0035: Hytale offline launch assumed a local identity

- **Status:** accepted
- **Severity:** p1
- **Area:** game/hytale
- **Found:** 2026-12-10
- **Guard:** test: rook-games/unofficial/hytale-offline/tests/Re.Module.HytaleOffline.Tests/HytaleOfflineTokensTests.cs
- **Source:** `rook-games/games/hytale/src/Re.Eco.Hytale/HytaleLaunch.cs`

## Symptom

`rl hytale play` defaults to offline mode and starts the stock client with a local name and UUID.
That path has no live evidence. The current client is reported to require an offline token, and the
HyPrism-era bypass was closed. A user with no Hytale account cannot currently prove that the
offline path starts a playable client, and the module must not claim it does.

The same blocker applies to acquiring game files: the official downloader needs device approval
tied to an account, and Rook bundles no mirror. A user-provided official archive or trusted full
build is the only account-free input the module accepts.

## Cause

The module treated "offline" as a local identity convention. It does not mint or present an
offline token, does not patch the client and does not run a local authentication server. That was
the correct boundary, but the client contract behind it was never verified.

## Decision

The official Hytale module keeps the stock local-identity path for older clients, but no longer
claims it is playable. The caveat, README and known gaps say the path is unverified, that current
clients may require an offline token, and that local testing without an account belongs to the
separate unofficial `hytale-offline` module. That module mints a local session, patches the client
and is explicitly outside the registry; it is not an official account path.

The official module does not fake a token, run a local auth server or patch the client. The accepted
cost is that `rl hytale play` can still start a client that refuses a world join; the user is told
before the launch and pointed at the test module. Exit condition: a recorded live run proves the
current client's offline contract, or an official offline-token flow is implemented through the
account/session seam.

## Guard

`HytaleOfflineTokensTests` locks the local test module's token shape and signature; the official
module's caveat is the user-facing boundary. No test can prove a live client accepts an offline
identity.
