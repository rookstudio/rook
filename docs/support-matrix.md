# Game and platform support matrix

Status: current · Owner: rook · Read next: [known-gaps.md](known-gaps.md)

Support is not one number: this page separates **how** a game is integrated from **how far** it is
verified.

## Integration levels

| Level | Meaning | Lives in |
|---|---|---|
| Native | Dedicated module for one game: own commands, install/launch, status, tests | `rook-games/games/<id>` |
| Family | Data pack for a closed family (BepInEx/Thunderstore or recursive MelonLoader) run by `recipes` | `rook-modules/modules/Re.Module.Recipes` |
| External launcher | Rook organizes the entry; Steam/other client owns install/update/launch (e.g. `steam`, `terraria`, `drg`) | modules |
| Library only | Imports/records launch recipe and metadata; does not own game files | `library` |
| Catalog only | Known in catalog, no effectful integration yet | `rl recipe catalog` |

## Verification levels

| Level | Meaning |
|---|---|
| Live-tested | Real client installed and started on a supported host; result recorded |
| Automated | Hermetic tests + module host suite with fake clients/stores/services |
| Unverified | Code path exists; no real client/platform run recorded |

Native integration and live testing are independent; catalog-only entries have no verification
level. A compiled module can be automated but not live-tested; a pack can be live-tested without a
compiled module.

## Official compiled games

Eleven compiled titles live in eight compiled modules under `rook-games/games/`: seven single-game
modules (`minecraft`, `hytale`, `terraria`, `rimworld`, `ss14`, `sunrise`, `drg`) plus the HoYo
family module `hoyo` (Genshin Impact, Honkai Impact 3rd, Honkai: Star Rail, Zenless Zone Zero).
Each module is a startup module; the base launcher names no game.

| Game | Integration | Verification | Notes |
|---|---|---|---|
| Minecraft: Java Edition | Native | Live-tested (opt-in) | Automated suite + opt-in live client journey. Guest-migrated with signed grants, host-owned account launch material, selected-file staging/export and host-held HTTP credential injection (CurseForge key). Prism discovery needs `RL_PRISM_INSTANCES`; extra store roots via `RL_KERNEL_STORE_ROOTS` (`kernel-store` grant). Vanilla/Fabric/Quilt/Forge/NeoForge, Java management, mods/modpacks, saves, accounts; game downloads/offline need a selected Microsoft account owning the game; `--demo` is account-free. Neutral server browser. |
| Hytale | Native | Automated | Official downloader, `accounts.hytale` host-trusted component, game-session minting, catalog mods with dependency resolution, managed Java, portable instances; all fake clients/hosts. Guest-migrated with grants, placeholders, selected-file staging/export and declared HTTP credential origins. Real service launch and offline token unverified; no bundled mirror. |
| Terraria | Native, external launcher | Automated | Live client unverified. Steam owns install/update/process; Rook hands install to Steam link and uses opt-in undocumented `workshop_download_item` for mods; owns surface and tModLoader enabled state; pins catalog version and refuses mismatch. Save snapshots, log diagnostics, captures, `.tmod` identity wired. Guest-migrated with grants, host handoff and selected-file export/import; data root needs `RL_TERRARIA_DATA`. |
| RimWorld | Native | Automated | Live client unverified. Temporary install layout; GOG/manual, Steam only if app manifest exists. Workshop by id/link via opt-in Steam convenience with dependency resolution; text search needs Steam Web API key (not offered). Journaled `ModsConfig`, `Player.log` diagnostics, preflighted profile apply. Guest-migrated with grants, host handoff, selected-file staging/export; needs `RL_RIMWORLD_DIR`, `RL_RIMWORLD_CONFIG`. |
| Space Station 14 | Native | Automated | Fake HTTP/processes; real server checks opt-in. Guest-migrated with grants, `ss14:session` host-trusted `accounts.ss14` component, host-proxied process query and server-browser share; guest sign-in/refresh refuse (registration host-owned). Hub browsing, saved-server join, account health, engine/content resolve/verify with Blake2b-256 blob sink, supervised launch/redial, diagnostics/repair, identity-preserving redial; custom server data root. |
| Sunrise | Native | Automated | Live client unverified. Unofficial; Rook owns install and starts `sunrise-client`; prepare/setup/play need a selected Microsoft account owning Minecraft: Java Edition. Shared `Re.GameKit.JavaRuntimeProvisioner`; server launch preview-only. Local `.smod`/native mods listed with manifest identity/enable state, save snapshots, diagnostics, captures, ledger playtime. Network content apply waits for signed registry/attestation. |
| Deep Rock Galactic | Native, external launcher | Automated | Live client unverified. Guest-migrated with grants; `RL_DRG_DIR`, `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`, declared mod.io origins, `drg-steam`/`steam-uri` handoff; required `drg-codec` host-trusted component inside `drg` (`components.json`), refused/skipped under `force-guest`; optional `drg-mint` provider is independent via `drg/integration@2`. Guest DRG stages `--file` local mods via `ISelectedFileAccess`; raw paths rejected when seam exists; arbitrary third-party URLs fail closed. |
| Honkai Impact 3rd | Native, external launcher | Automated | Module `hoyo`. Live Windows client + Sophon patch unverified. Guest-migrated; host-mediated process/handoff (`steam-uri` launchable, explicit roots). Shared HoYo discovery, HYP global mandatory-version check, presence verification, consented Play hand-off to HoYoPlay/Steam. Modern HoYoPlay root probed first; HYP log/capture paths; Steam-owned install skips HYP check. Apply/repair refuse `NotOwned` and name `rl honkai update open --allow-launch`. |
| Honkai: Star Rail | Native, external launcher | Automated | Module `hoyo`. Same limits. Guest-migrated with explicit roots. HoYoPlay default root live-confirmed; no verified Steam edition so Steam path inactive/no invented `app.info`. Explicit-root discovery, HYP `hkrpg_global` check, presence, diagnostics/captures, consented HoYoPlay hand-off (`--direct` starts client). Refusals name `rl hsr update open --allow-launch`. |
| Genshin Impact | Native, external launcher | Automated | Module `hoyo`. Same limits. Guest-migrated. CN `YuanShen.exe` not claimed by global `hk4e_global`; not on Steam so Steam path inactive. Explicit-root discovery, HYP `hk4e_global` check, presence, diagnostics/captures, consented hand-off (`--direct`). Refusals name `rl genshin update open --allow-launch`. |
| Zenless Zone Zero | Native, external launcher | Automated | Module `hoyo`. Same limits. Guest-migrated. Steam app `4162040` (since 2026-06-17) has unverified layout and variable `LocalLow` company folder, so neither Steam nor user-data paths claimed/no `app.info`. Explicit-root discovery, HYP `nap_global` check, presence, diagnostics/captures, consented hand-off (`--direct`). |

**Guest placement status.** Every game uses one model; official status changes admission, trust and
placement only, never the API. Third-party modules without `sandbox.grants.json` run in-process
with the full `IModuleConfiguration` API; signed grants opt into guest placement/acceptance.
Placement is host policy (`modules.placement`: `official-guest` default, `official-in-process`,
`in-process`, `force-guest`), not a module-selected mode; `sandbox.grants.json` is a signed
capability declaration, not an authority grant. Sunrise, SS14, HoYo family, RimWorld, Terraria,
Minecraft, Hytale and DRG have signed grants and guest tests. Hytale/SS14 account providers and
DRG's `drg-codec` are host-trusted components inside their packages; `force-guest` skips them
(DRG pak operations fail closed; main module still loads). `drg-mint` is independent. Official
packages without grants are transition in-process only and not `force-guest` eligible; guest
placement is Linux x86-64 only. On platforms without guest runtime, granted/ungranted resolve
in-process under non-strict policies and `force-guest` refuses. An explicit per-module unsandboxed
grant overrides guest placement for a granted package outside `in-process`/`force-guest`;
`force-guest` ignores grants and fails closed. Persistent guest setup roots require explicit
settings: RimWorld `RL_RIMWORLD_DIR`, `RL_RIMWORLD_CONFIG`; Terraria `RL_TERRARIA_DATA`; Minecraft
`RL_PRISM_INSTANCES`, `RL_KERNEL_STORE_ROOTS` (under `kernel-store`); Hytale `RL_HYTALE_ROOT`,
`RL_HYTALE_GAME_DIR`, `RL_HYTALE_USER_DATA`; HoYo `RL_GENSHIN_DIR`, `RL_HONKAI_DIR`, `RL_HSR_DIR`,
`RL_ZZZ_DIR`, `RL_HOYOPLAY_DIR`; DRG `RL_DRG_DIR`; Steam handoff `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`.
Supported guest contributions: game/status, doctor probes, content-sort, share, netplay,
server-browser (+join), launch extensions, plugin attachments, vocabulary, fixed plugin exports,
contract extension points. Unsupported: `accountProvider`, `storeIntegration`, `daemonHandler`.
Credentials are host-resolved (`usage: http` header injection per hop, `usage: launch`/`tool`
placeholders; values never reach guest; `launchable.process-start` injects none). Account launch
secrets use host-proxied `IAccountLaunchWorkflow` with manifest-declared capability and one-shot
consent. Large share payloads use host-owned chunked blob staging; share apply gets one-shot
consent only for declared prefixes/launchables.

## Official family packs

`recipes` ships data-driven family support: **333 packs** (314 generated + 19 curated). Generated:
278 BepInEx 5/6 and 36 recursive MelonLoader. Catalog lists **412 Thunderstore games** at the pinned
2026-12-08 schema revision; **79 entries have no recipes pack** (Hytale is the compiled module;
78 are catalog-only). `rl recipe catalog` prints reasons.

| Game | Integration | Verification | Notes |
|---|---|---|---|
| Valheim | Family (curated) | Automated | Fake Steam/Thunderstore; live unverified. Steam owns install; BepInEx/packages pack-owned. One `install` instance, loader-log diagnostics, verify/repair, config-aware sharing, content/update/backup, Steam captures, signed feed check/update/rollback, mod lifecycle, direct/Steam handoff. |
| R.E.P.O. | Family (curated) | Automated | Same runtime; Steam handoff only (no direct launch). Pack profiles declare safe preservation of genuine local extra mods across received-profile updates. |
| WEBFISHING (GDWeave) | Family (curated) | Automated | Steam discovery found library but game not installed; no client run. GDWeave 2.0.14 reviewed pin; `winmm.dll` proxy; mods under `GDWeave/mods`. |
| Titanfall 2 (Northstar) | Family (curated) | Automated | Same discovery, no Windows client run. Northstar 1.31.16 pin; loader owns `Northstar/NorthstarLauncher.exe`, `launch.default: loader`, merged profiles keep built-in mods. |
| 12 Shimloader games | Family (curated) | Automated | Astroneer, BIGFOOT, Dread Hunger, Escape from Playtime, Goat Simulator 3, Grain Rot, MECCHA CHAMELEON, MINOS, Permafrost, RV There Yet?, SOULCALIBUR VI, Windrose share reviewed `unreal_shimloader` 1.1.7; structural tests only. |
| 314 generated packs | Family | Unverified | Generated from pinned snapshot; supply/schema gated, no individual live install. Each profile is a content instance (`<pack>/<profile>`, `install` alias) with diagnostics/verify/share/mod, content/update/backup, Steam captures and signed feed check/update/rollback. Update policy `latest` (Thunderstore has no reviewed game-version range); classic MelonLoader/other families catalog-only; no save/netplay adapter claimed. |
| 79 catalog-only | Catalog only | — | No pack/module: another loader family, unexpressible install rules, or no supported store binding. |

Every catalog game is listed; a game installs/launches only through a pack or compiled module.
Use `rl recipe catalog <query>` for one game's state/reason.

## Other surfaces

| Surface | Integration | Verification | Notes |
|---|---|---|---|
| Installed Steam apps | External launcher | Automated | Fake Steam roots; live unverified. Steam owns install/verify/compat tool/process; Rook hands install/verify via Steam deep links and argument-free launch to `steam://run/<appid>`; explicit args use Steam front end. Status reads transfer counters and compat mapping read-only. `steam.status` adds only a compact app-bar status flyout (connected/not found + installed count); installed titles stay Library cards with no duplicate Steam screen. `steam workshop --verify` measures size (not hash). `workshop download <app> <ids> --allow-launch` uses undocumented Steam convenience, waits for settle, never auto-updates. |
| Proton/Wine tools | External launcher / Linux | Automated | Linux-only bundled module (`platforms:["linux"]`). Fake roots/compat tools; live launch unverified. `proton` discovers Steam/custom/managed tools, installs pinned archives from seven providers (GE-Proton, Proton-CachyOS stable/preview, DW-Proton, Proton-Wineland, Proton-EM, Proton-RTSP, Luxtorpeda), filters by host/arch, refreshes SHA-512-pinned catalog and prunes cache, moves managed builds to newest offer, prefix tools (DXVK/VKD3D). |
| Local library entries | Library only | Automated | Bundled `library` core shows platform games and local recipes with overlay; `library.local` owns native/Wine/Proton/emulator/wrapper recipes, `library add`, profiles, `library scan`. Native scan: freedesktop entries (Linux), Start Menu `.lnk` games (Windows), `/Applications` `.app` (macOS); `--from executables --root` walks Windows `.exe`/Linux executables/macOS bundles. Native directories for installers/art; Proton profiles Linux-only; Wine requires system/mounted support. |
| Netplay | Platform capability | Automated | Sidecar state/control + opt-in live Linux host/guest script + Windows CI smoke. TCP/UDP tunnels, typed invite/status payloads, admission, reconnect, relay directory, revocation watermark. Desktop `netplay.status` companion view has active-session priority, Join by invite, Host via reviewed form, copy invitation and stop; optional profile attachment uses the bounded outer `RLPARTYE1` envelope (raw `RLPARTY1` unchanged; Sharing preview/consent required; disabled Sharing joins raw). Minecraft/Terraria/SS14 adapters have fake-launch tests; no live join verified; Valheim has no adapter. |
| Shared profiles | Platform capability | Automated | Portable codes, feeds, attachments; content manifests/per-file selection for compiled adapters and Recipes; checkpointed apply with rollback; source-built desktop Sharing view over private surface exchange (paste limits, `.rlshare` picker, preview/consent, copy/publish/update, per-profile toggles). Per-received-profile preservation of genuine local extras is declared only by Recipes (including R.E.P.O.); managed changes/deletions/collisions and unknown targets stop with `share.preserve-conflict`, force never bypasses; other adapters refuse `share.preserve-unsupported`. No hosted discovery/account backend. Attachments cap 24 MiB. |

## Where the evidence lives

- Hermetic and opt-in rows: [`integration-matrix.md`](integration-matrix.md).
- Deliberate limits/unverified paths: [`known-gaps.md`](known-gaps.md).
- Platform policy/requirements: [`install.md`](install.md).
- Maturity/contract policy: [`../STATUS.md`](../STATUS.md).

A green gate proves automated rows only; it does not turn an unverified live path into a supported one.
