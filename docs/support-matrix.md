# Game and platform support matrix

Status: current · Owner: rook · Read next: [known-gaps.md](known-gaps.md)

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
live-tested; a data pack can be live-tested without a compiled module. A catalog-only entry is not
assigned a verification level because it has no integration.

## Official compiled games

These are the eleven compiled game modules under `rook-games/games/` on this line (the shared HoYo
family library under `games/hoyo` is not a game). Each game is a startup module; the base launcher
contains no game name or launch branch.

| Game | Integration | Verification | Notes |
|---|---|---|---|
| Minecraft: Java Edition | Native | Live-tested (opt-in) | Automated module/host suite plus the opt-in live client journey. Vanilla and Fabric/Quilt/Forge/NeoForge instances, Java management, mods and modpacks, saves, accounts; game-file downloads and offline play require a selected Microsoft account that owns the game, and `--demo` is the account-free official demo path. The neutral server browser reads `servers.dat` and resolves saved servers to the game launch command through `IServerBrowserJoin`; approved archive installs join the same deployment lockfile, and `shaderpacks` is part of the save set. Pack generations record provenance and support platform check, pin, apply and rollback. |
| Hytale | Native | Automated | Official downloader, official OAuth account provider and game-session minting, catalog mods with dependency resolution, managed Java and portable instances; all paths use fake clients and hosts. A real service launch is unverified. Offline launch passes a local name and UUID, but the current client may require an offline token; no live run proves the path, and no mirror is bundled. Platform content apply uses the same mods service; profile sharing, game-neutral enable/disable and screenshot captures are wired, and renamed files are pruned only by the deployment journal. No client patching, local auth server or account-store reads. |
| Terraria | Native, external launcher | Automated | A live client run is unverified. Steam owns install, update and process; Rook hands install to Steam's direct link and uses the opt-in, undocumented `workshop_download_item` convenience for mods; the module owns the surface and tModLoader enabled-mod state; platform content apply installs Workshop mods through the same service; a pinned version is verified against the current catalog and refused on mismatch. Save snapshots, bounded log diagnostics, captures and `.tmod` internal identity are wired; catalog version fields are mapped to the real tMLAPIs semantics. |
| RimWorld | Native | Automated | Temporary install layout; a live client run is unverified. GOG or manual install; Steam is used only when an app manifest already exists. Workshop items install by id or Steam Community link through the opt-in, undocumented Steam client `workshop_download_item` convenience and resolve declared dependencies among installed mods; text search of the Workshop needs a Steam Web API key and is not offered. Platform content apply toggles the installed set through the journaled ModsConfig path. `Player.log` diagnostics and a preflighted profile apply (game version, DLC, dependencies) are wired. |
| Space Station 14 | Native | Automated | Fake HTTP/processes; real server checks are opt-in. Hub browsing with saved-server join to the game launch route, SS14 sign-in and account health facts, engine/content resolution and verification with a shared Blake2b-256 blob transfer sink, supervised launch, redial. Diagnostics and default single-instance resolution, same-version engine/content verify and repair, and identity-preserving redial are wired; a configured custom engine source is exclusive and never falls back to the official CDN. No user-content apply: server content is engine state, not a mod profile. |
| Sunrise | Native | Automated | A fake client/archive; a live client run is unverified. Unofficial integration; Rook owns the install and starts `sunrise-client` directly, and prepare/setup/play require a selected Microsoft account that owns Minecraft: Java Edition. Managed and system Java use the shared `Re.GameKit.JavaRuntimeProvisioner`; server launch is preview-only. Local `.smod`/native mods are listed with their real manifest identity and enable state, save snapshots, log diagnostics and captures are wired, and playtime is projected from the platform ledger by the surfaces. Network content apply waits for the signed registry/attestation seam. |
| Deep Rock Galactic | Native, external launcher | Automated | A fake Steam library; a live client run is unverified. Steam owns install and process; Rook hands install to Steam's direct link and owns named mod profiles, the local mod library, mod.io links, audit, verify and backups. The official package builds and installs a plain `mods_P.pak` from profile mods. It does not ship cooked-asset patches, a proxy DLL, game art or `-disablemodding`; the separately installed `drg-mint` module supplies the Mint asset plan and runtime file. |
| Honkai Impact 3rd | Native, external launcher | Automated | A fake install, Steam registry entry and process starter; a live Windows client run and the Sophon patch are unverified. Descriptor-driven shared HoYo discovery, the public HYP global-branch mandatory-version check, presence verification (`ChecksKind: presence`) and a consented Play hand-off to HoYoPlay or Steam. The modern HoYoPlay game root is probed first; log diagnostics and screenshot captures use HYP-published paths; a Steam-owned install skips the HYP check. Apply and repair refuse `NotOwned` and name `rl honkai update open`. |
| Honkai: Star Rail | Native, external launcher | Automated | A fake install, a fake HYP response and a fake process starter; a live Windows client run and the Sophon patch are unverified. The HoYoPlay default root is live-confirmed. No Steam edition was verified, so the Steam path is inactive and no `app.info` check is invented. Explicit-root discovery, the public HYP `hkrpg_global` mandatory-version check, presence verification, log diagnostics and screenshot captures, and a consented HoYoPlay hand-off (`--direct` starts the client). Apply and repair refuse `NotOwned` and name `rl hsr update open`. |
| Genshin Impact | Native, external launcher | Automated | A fake install, a fake HYP response and a fake process starter; a live Windows client run and the Sophon patch are unverified. The CN build uses `YuanShen.exe`, which the global `hk4e_global` descriptor does not claim; Genshin is not on Steam, so the Steam path is inactive and no `app.info` check is invented. Explicit-root discovery, the public HYP `hk4e_global` mandatory-version check, presence verification, log diagnostics and screenshot captures, and a consented HoYoPlay hand-off (`--direct` starts the client). Apply and repair refuse `NotOwned` and name `rl genshin update open`. |
| Zenless Zone Zero | Native, external launcher | Automated | A fake install, a fake HYP response and a fake process starter; a live Windows client run and the Sophon patch are unverified. Steam ships the game since 2026-06-17 with app id `4162040`, but its library layout is unverified and the `LocalLow` company folder varies between builds, so neither Steam nor user-data paths are claimed and no `app.info` format is invented. Explicit-root discovery, the public HYP `nap_global` mandatory-version check, presence verification, log diagnostics and screenshot captures, and a consented HoYoPlay hand-off (`--direct` starts the client). Apply and repair refuse `NotOwned` and name `rl zzz update open`. |

## Official family packs

Rook's `recipes` module ships the data-driven family support. The current generated supply is
**333 packs**: 314 generated packs plus 19 curated packs. Of the generated packs, 278 target
BepInEx 5/6 and 36 target recursive MelonLoader. The catalog lists **412 Thunderstore games** at
the pinned 2026-12-08 schema revision, including games the family cannot express. **79 entries
have no recipes pack; Hytale is the compiled module above, and the other 78 are catalog-only.** `rl recipe catalog` prints the
reason for each.

| Game | Integration | Verification | Notes |
|---|---|---|---|
| Valheim | Family (`recipes`, curated pack) | Automated | Fake Steam/Thunderstore path; a live client run is unverified. Steam owns install; BepInEx and packages are pack-owned. One `install` instance, loader-log diagnostics, file verify/repair, config-aware profile sharing, platform content/update/backup, Steam screenshot captures, signed feed generations with check/update/rollback, mod search/update/enable/disable, and direct or Steam handoff. |
| R.E.P.O. | Family (`recipes`, curated pack) | Automated | Fake Steam/Thunderstore path; a live client run is unverified. Same runtime as Valheim; one `install` instance, loader-log diagnostics, verify/repair, profile sharing, platform content/update/backup, Steam screenshot captures, signed feed generations with check/update/rollback and the mod lifecycle. Steam handoff only; the pack has no direct launch mode. |
| WEBFISHING (GDWeave) | Family (`recipes`, curated pack) | Automated | Fake Steam/Thunderstore path; live Steam discovery found the library but the game is not installed, and no client run is recorded. GDWeave 2.0.14 is a reviewed pin; `winmm.dll` is the top-level proxy and mods map under `GDWeave/mods`. |
| Titanfall 2 (Northstar) | Family (`recipes`, curated pack) | Automated | Fake Steam/Thunderstore path; live Steam discovery found the library but the game is not installed, and no Windows client run is recorded. Northstar 1.31.16 is a reviewed pin; the loader owns `Northstar/NorthstarLauncher.exe`, `launch.default` is `loader`, and merged profiles preserve built-in mods under `Northstar/R2Northstar/mods`. |
| 12 Shimloader games | Family (`recipes`, curated packs) | Automated | Astroneer, BIGFOOT, Dread Hunger, Escape from Playtime, Goat Simulator 3, Grain Rot, MECCHA CHAMELEON, MINOS, Permafrost, RV There Yet?, SOULCALIBUR VI and Windrose reuse the reviewed `unreal_shimloader` 1.1.7 archive. Structural pack/catalog tests only; no live client run is recorded. |
| 314 generated packs | Family (`recipes`) | Unverified | Generated from the pinned ecosystem snapshot. The supply and schema are gated, but no individual game install is live-tested. Each named profile is a platform content instance (`<pack>/<profile>`) with `install` as the active-profile alias; packs have the same diagnostics/verify/share/mod, platform content/update/backup, Steam-capture and signed-feed check/update/rollback surface as the curated packs. Update policy is truthfully `latest` because Thunderstore publishes no reviewed game-version range; classic MelonLoader and other loader families remain catalog-only, and no game save or netplay adapter is claimed. |
| 79 catalog-only entries | Catalog only | — | No recipes pack and no compiled module. Another loader family, install rules the closed family cannot express, or no supported store binding. |

Every game in the catalog is listed. A game can be installed and launched only through a pack or a
compiled module above; a catalog entry alone is not an integration. Use
`rl recipe catalog <query>` to see one game's support state and reason.

## Other surfaces

| Surface | Integration | Verification | Notes |
|---|---|---|---|
| Installed Steam apps | External launcher | Automated | Fake Steam roots. A live client run is unverified. Steam owns install, verification, compatibility tool and process; Rook hands install/verify to Steam's browser-protocol deep links and an argument-free launch to Valve's documented `steam://run/<appid>` URL. Explicit game arguments use Steam's client front end. Status reads Steam's transfer counters and the per-app or global compatibility mapping without writing. `steam workshop --verify` measures recorded Workshop items against Steam's `size`; it is a size check, not a hash. `steam workshop download <app> <ids> --allow-launch` uses the undocumented Steam client `+workshop_download_item` convenience, waits for the content to settle and never auto-updates it. |
| Proton/Wine compatibility tools | External launcher / Linux | Automated | Linux only by design: the bundled module declares `platforms:["linux"]`, so the base archive ships it on Linux and omits it on Windows and macOS where Proton/Wine compatibility tools do not apply. Fake Steam roots and compatibilitytools.d. A live Proton launch is unverified. `proton` discovers Steam, custom and managed tools, installs only pinned archives from seven Proton providers (GE-Proton, Proton-CachyOS stable and preview, DW-Proton, Proton-Wineland, Proton-EM, Proton-RTSP and Luxtorpeda), filters and installs by host or explicit architecture, refreshes a SHA-512-pinned runtime catalog and prunes its archive cache, moves managed builds to the newest offer in their provider and channel with mapping migration, manages four Kron4ek Wine runners, DXVK/VKD3D components with stable/preview/legacy channel selection, prefixes and parsed launch options (`--set`/`--unset`, tokens, warnings, command preview), and edits Steam compatibility files only while Steam is closed, with a backup and read-back verification. |
| Local library entries | Library only | Automated | The bundled `library` core shows every platform game and local recipe with overlay; `library.local` owns native, Wine, Proton, emulator and wrapper recipes plus `library add`, profiles and `library scan`. `scan` uses the host's native source: freedesktop Game entries on Linux, Start Menu `.lnk` shortcuts whose target path looks like a game on Windows and `/Applications` `.app` bundles whose `LSApplicationCategoryType` names games on macOS; explicit `--from executables --root` walks Windows `.exe`, Linux executables and macOS bundles on any host. No path needs a third-party launcher. Installer and artwork defaults use the host's native per-user directories; Proton profiles are Linux-only and Wine is refused on Windows. The Linux-bundled `proton` provider and optional registry providers `library.import`, `library.install` and `library.metadata` add managed runners/components, launcher imports, typed installers and online metadata without changing the core; Steam, GOG, Epic and Rook exports import on every host, while Lutris/Heroic/Bottles/RetroArch are Linux-only. A local recipe launches through `LaunchWorkflow`; a game entry returns the game's own typed play command. |
| Netplay | Platform capability | Automated | Sidecar state/control tests plus the opt-in live Linux host/guest script; Windows CI smoke. TCP/UDP tunnels, typed invite/status payloads, admission, reconnect, relay directory and revocation watermark. Minecraft, Terraria and SS14 adapters have fake-launch tests; no game join is live-verified yet and Valheim has no adapter. |
| Shared profiles | Platform capability | Automated | Portable codes, feeds and attachments; content manifests and per-file selection for compiled adapters and Recipes; checkpointed apply with rollback; no hosted discovery or account backend. Attachments are capped at 24 MiB. |

## Where the evidence lives

- Hermetic and opt-in integration rows: [`integration-matrix.md`](integration-matrix.md).
- Deliberate limitations and unverified paths: [`known-gaps.md`](known-gaps.md).
- Platform policy and requirements: [`install.md`](install.md).
- Project maturity and contract policy: [`../STATUS.md`](../STATUS.md).

A green gate proves the automated rows. It does not turn an unverified live path into a supported
one.
