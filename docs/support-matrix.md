# Game and platform support matrix

Support is not one number. This page separates **how** a game is integrated from **how far** that
integration has been verified. A generated data pack and a compiled module are both real support,
but they are not the same claim.

## Integration levels

| Level | Meaning | Where it lives |
|---|---|---|
| Native integration | A dedicated module for one game: its own commands, install or launch path, status and tests. | `rook-games/games/<id>` |
| Family integration | A data pack for a closed family (BepInEx/Thunderstore or recursive MelonLoader) executed by the shared `recipes` runtime. | `rook-modules/modules/Re.Module.Recipes` |
| External launcher | Rook organizes the entry and hands install, update and launch to another client, such as Steam. | `steam`, `terraria`, `drg` |
| Library only | Rook imports or records a launch recipe and metadata; it does not own the game files. | `library` |
| Catalog only | Rook knows the game in its catalog but has no effectful integration for it yet. | `rl recipe catalog` |

## Verification levels

| Level | Meaning |
|---|---|
| Live-tested | A real client was installed and started on a supported host, and the result was recorded. |
| Automated | Hermetic tests and a module host suite exercise the integration with fake clients, stores or services. |
| Unverified | The code path exists but no real client or platform run has been recorded. |

Native integration and live testing are independent. A compiled module can be automated but not
live-tested; a data pack can be live-tested without a compiled module.

## Official compiled games

These are the seven games under `rook-games/games/` on this line. Each is a startup module; the
base launcher contains no game name or launch branch.

| Game | Integration | Verification | Notes |
|---|---|---|---|
| Minecraft: Java Edition | Native | Automated module/host suite plus the opt-in live client journey | Vanilla and Fabric/Quilt/Forge/NeoForge instances, Java management, mods and modpacks, saves, accounts. |
| Hytale | Native | Automated module/host suite; official downloader paths with a fake client; a real service launch is unverified | Offline-first install and launch; no patching, local auth server or account-store reads. |
| Terraria | Native, external launcher | Automated module/host suite; a live client run is unverified | Steam owns install, update and process; the module owns the surface and tModLoader enabled-mod state. |
| RimWorld | Native | Automated module/host suite with a temporary install layout; a live client run is unverified | GOG or manual install; Steam is used only when an app manifest already exists. |
| Space Station 14 | Native | Automated module/host suite with fake HTTP/processes; real server checks are opt-in | Hub browsing, SS14 sign-in, engine/content resolution and verification, supervised launch, redial. |
| Sunrise | Native | Automated module/host suite with a fake client/archive; a live client run is unverified | Rook owns the install and starts `sunrise-client` directly; server launch is preview-only. |
| Deep Rock Galactic | Native, external launcher | Automated module/host suite with a fake Steam library; a live client run is unverified | Steam owns install and process; Rook owns named mod profiles and the external pak. Proton is the Linux path. |

## Official family packs

Rook's `recipes` module ships the data-driven family support. The current generated supply is
**316 packs**: 314 generated packs plus the curated Valheim and R.E.P.O. packs. Of the generated
packs, 278 target BepInEx 5/6 and 36 target recursive MelonLoader. The catalog lists **412
Thunderstore games** at the pinned 2026-12-08 schema revision, including games the family cannot
express; the 96 entries without a pack are catalog-only, and `rl recipe catalog` prints the reason
for each.

| Game | Integration | Verification | Notes |
|---|---|---|---|
| Valheim | Family (`recipes`, curated pack) | Automated pack tests plus a fake Steam/Thunderstore path; a live client run is unverified | Steam owns install; BepInEx and packages are pack-owned. Direct or Steam handoff. |
| R.E.P.O. | Family (`recipes`, curated pack) | Automated pack tests plus a fake Steam/Thunderstore path; a live client run is unverified | Same runtime as Valheim; direct or Steam handoff. |
| 314 generated packs | Family (`recipes`) | Generated from the pinned ecosystem snapshot; not individually live-tested | Closed BepInEx/MelonLoader family only. A pack exists only when the family can express the game. |
| Remaining catalog games | Catalog only | Catalog entry only | Another loader family, install rules the closed family cannot express, or no supported store binding. |

Every game in the catalog is listed, but only a pack can be installed and launched. Use
`rl recipe catalog <query>` to see one game's support state and reason.

## Other surfaces

| Surface | Integration | Verification | Notes |
|---|---|---|---|
| Installed Steam apps | External launcher | Automated discovery/status tests with fake Steam roots; a live client run is unverified | Steam owns download, compatibility tool and process. Rook lists and hands off. |
| Local library entries | Library only | Automated module tests | Imports from Lutris, Steam shortcuts, Heroic, GOG, Bottles and RetroArch; native, Wine, Proton, emulator and wrapper launch recipes. |
| Netplay | Platform capability | Sidecar state/control tests plus the opt-in live Linux host/guest script; Windows CI smoke | TCP/UDP tunnels, invites, admission, reconnect. A live client join is verified per game only where the matrix says so. |
| Shared profiles | Platform capability | Automated sharing tests | Portable codes, feeds and attachments; no hosted discovery or account backend. |

## Where the evidence lives

- Hermetic and opt-in integration rows: [`integration-matrix.md`](integration-matrix.md).
- Deliberate limitations and unverified paths: [`known-gaps.md`](known-gaps.md).
- Platform policy and requirements: [`install.md`](install.md).
- Project maturity and contract policy: [`../STATUS.md`](../STATUS.md).

A green gate proves the automated rows. It does not turn an unverified live path into a supported
one.
