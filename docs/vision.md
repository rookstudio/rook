# Vision and non-goals

Status: current · Owner: rook · Read next: [architecture.md](architecture.md), [proposed ADR 0002](adr/0002-module-isolation.md)

Rook is an open-source, local-first platform for gaming environments. Managing PC games usually
means several unrelated launchers, mod managers, runtime installers and multiplayer tools, each
with its own profile and update model. Rook explores a shared host that preserves each game's
requirements instead of forcing every game into one launcher model.

The core is neutral: no game name, command group or game-specific branch. Games, account providers
and other capabilities arrive as startup modules. The platform provides reusable mechanisms; each
ecosystem keeps its own behavior.

## Origin

Rook began as a personal launcher experiment: could ecosystems with incompatible launch paths share
one local hub instead of one launcher each? The first versions were a private tool tested on real
games. Once a Java install, a store handoff and a BepInEx family shared one library without sharing
a launch path, the project grew beyond that private scope.

## Principles

1. **Local-first.** No mandatory account, hosted profile directory or cloud service. Local state
   lives in XDG directories and remains useful offline.
2. **A neutral core.** The base artifact contains no game name, command group or game-specific
   branch. Games are startup modules.
3. **Games keep their own behavior.** Minecraft owns Java and instances, Steam-owned games hand off
   to Steam, and family packs handle closed loader families as data.
4. **Controlled change.** Public surfaces are recorded by approval tests and contract locks. A
   change during stabilization is deliberate and reviewed; the locks are not a frozen ABI.
5. **Explicit trust.** Packages are signed and manifests verified. Signatures decide admission;
   they do not sandbox executable module code.
6. **Boring distribution.** Releases are signed static files, not an API dependency. A community
   publisher can host a registry without changing the launcher.

## Non-goals

- Replacing Steam, GOG, Epic or another store. Rook hands off where the store owns the game.
- Circumventing DRM, anti-cheat or store authentication.
- Providing a mandatory hosted account, telemetry service or profile directory.
- Guaranteeing compatibility with every game or sandboxing third-party modules.
- Shipping a VPN product; netplay is an optional transport.
- Claiming support for a platform that has not been built and started there.

## Current stage

Pre-release; no supported public release. First-party integrations exist, but contracts and some
storage formats are still stabilizing. See [`../STATUS.md`](../STATUS.md).
