# FR-0158: Prefixed game ids missed netplay adapters and Discord join secrets

- **Status:** fixed
- **Severity:** p1
- **Area:** module/netplay
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook/tests/Re.Module.Sdk.Tests/NetplayRegistryTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Discord.Tests/DiscordTests.cs
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/src/Re.Module.Contracts/NetplayContracts.cs`

## Symptom

A party invite or session carrying the fully qualified `eco:minecraft` game id did not find the
Minecraft `INetplayGame` adapter registered under `minecraft`. The same mismatch in
`DiscordPresenceService` filtered the invite out before `DiscordActivityFactory` could publish a
join secret, even though the factory itself also used exact game-id matching. Game-id spelling
depended on which caller wrote the session.

## Cause

`NetplayGameRegistry.Find` and Discord's presence tick used ordinal equality; the alias rule was
implicit in some wire paths and never centralized.

## Resolution

`NetplayGameRegistry.Find` now prefers an exact match and then tries the `eco:`-qualified alias
(and the inverse short alias) without changing adapter short ids or the `RLPARTY1` wire format.
`DiscordActivityFactory` exposes one alias matcher used by both the factory and
`DiscordPresenceService`'s invite gate, so eco-prefixed sessions publish join secrets for the same
game.

## Prevention

`NetplayRegistryTests` covers exact, alias, inverse alias and exact `Remove` behavior;
`DiscordTests` has factory and service-level eco-alias join-secret cases. The launcher gate runs
both suites.
