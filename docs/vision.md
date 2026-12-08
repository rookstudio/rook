# Vision and non-goals

Rook exists because managing PC games often means maintaining several unrelated launchers, mod
managers, runtime installers and multiplayer tools, each with its own profile and update model.

Rook explores a different approach: a **shared, local-first platform for gaming environments**
that preserves the requirements of each individual game.

## Principles

1. **Local-first.** The launcher works without a Rook account, a hosted profile directory or a
   mandatory cloud service. Local state lives in XDG directories and remains useful offline.
2. **A neutral core.** The base artifact contains no game name, game command group or game-specific
   branch. Games are startup modules; the platform provides reusable mechanisms.
3. **Games keep their own behavior.** Rook does not force every game into one launcher model.
   Minecraft owns Java and instances, Steam-owned games hand off to Steam, and a family runtime
   handles a closed set of similar BepInEx/Thunderstore games as data.
4. **Controlled change.** Public surfaces are recorded by approval tests and contract locks. A
   change is allowed during stabilization, but it is deliberate and reviewed. The locks are not a
   claim that the ABI is frozen.
5. **Explicit trust.** Packages are signed, manifests are verified and installs are journalled.
   Signatures decide admission; they do not sandbox executable module code.
6. **Boring distribution.** Releases are signed static files, not an API dependency. A community
   publisher can host a registry without changing the launcher.

## What Rook wants to be

- A universal game launcher and mod manager for the games it actually integrates.
- A local environment that advanced users can script through a CLI.
- A modular platform for integrating game ecosystems without putting game names in the core.
- A project that is honest about which paths are tested, which are experimental and which do not
  exist yet.

## Non-goals

- Replacing Steam, GOG, Epic or another store. Rook hands off where the store owns the game.
- Circumventing DRM, anti-cheat or store authentication.
- Providing a mandatory hosted Rook account, telemetry service or profile directory.
- Guaranteeing compatibility with every game in existence.
- Sandboxing third-party modules. They are trusted code.
- Shipping a VPN product. Netplay is an optional transport, not a system driver.
- Claiming support for a platform that has not been built and started on that platform.

## Current stage

Rook is in active development. The first public release works, and first-party game integrations
exist, but the extension contracts and some storage formats are still being stabilized. See
[`../STATUS.md`](../STATUS.md) for the current maturity, platform and compatibility position.
