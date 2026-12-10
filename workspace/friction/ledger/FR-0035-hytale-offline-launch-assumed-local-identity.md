# FR-0035: Hytale offline launch assumed a local identity

- **Status:** open
- **Severity:** p1
- **Area:** game/hytale
- **Found:** 2026-12-10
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

## Next

Determine the current client's offline contract with a real launch. If an official offline token
flow exists, implement it through the existing account/session seam without faking a token, local
auth server or patched client. If it does not exist, refuse offline play with an actionable message
and require online play; keep the local profile only for a client version that accepts it.

## Guard

No test can prove a live client accepts an offline identity. The exit criterion is a recorded live
run on the current client, plus a refusal path that names the account requirement when it does not.
