# Vision and non-goals

Status: current · Owner: rook · Read next: [architecture.md](architecture.md), [proposed ADR 0002](adr/0002-module-isolation.md)

Rook is an open-source, local-first platform for gaming environments. PC gaming normally means
unrelated launchers, mod managers, runtime installers and multiplayer tools, each with its own
profile and update model. Rook shares one host while each ecosystem keeps its own behavior.

The core is neutral: no game name, command group or game-specific branch. Games, account providers
and other capabilities arrive as startup modules. Rook began as a personal launcher experiment;
once a Java install, a store handoff and a BepInEx family shared one library without sharing a
launch path, it grew beyond that private scope.

## Principles

1. **Local-first.** No mandatory account, hosted profile directory or cloud service. XDG state remains useful offline.
2. **Neutral core.** The base artifact contains no game name, command group or branch.
3. **Games keep their behavior.** Minecraft owns Java/instances, Steam-owned games hand off to Steam, family packs handle closed loader families as data.
4. **Controlled change.** Public surfaces are recorded by approval tests and contract locks; during stabilization changes are deliberate, not a frozen ABI.
5. **Explicit trust.** Packages are signed and manifests verified; signatures decide admission and do not sandbox executable code.
6. **Boring distribution.** Releases are signed static files, not an API dependency; a community publisher can host a registry without changing the launcher.

## Non-goals

- Replacing Steam, GOG, Epic or another store; Rook hands off where the store owns the game.
- Circumventing DRM, anti-cheat or store authentication.
- Mandatory hosted accounts, telemetry or a profile directory.
- Compatibility with every game or sandboxing third-party modules.
- Shipping a VPN product; netplay is an optional transport.
- Claiming support for a platform not built and started there.

Current stage: pre-release, no supported public release; contracts and some storage formats are
stabilizing. See [`../STATUS.md`](../STATUS.md).
