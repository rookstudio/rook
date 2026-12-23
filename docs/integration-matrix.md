# External integration matrix

Status: current · Owner: rook · Read next: [support-matrix.md](support-matrix.md)

This page records the evidence behind each integration. It is not the support-level matrix: see
[`support-matrix.md`](support-matrix.md) for the native/family/external/library/catalog
classification and the live-tested/automated/unverified level of each surface.

Hermetic gate = fake services and no real game client. Opt-in = a command outside `gate.sh`.
Native/manual = requires a host or account this Linux checkout cannot provide. The former
top-level live-test opt-in harness has been removed; every opt-in row below names a script or
command that still exists in this checkout.

| Integration | Hermetic gate | Opt-in command | Status / known limit |
|---|---|---|---|
| Minecraft client journey | stub Java/command harness + module host suite | `./scripts/check-minecraft-live.sh artifacts/rl-publish/rl <minecraft-module.tar.gz>` | installs the packaged module, fetches the game files and a real Temurin JVM, client reaches LWJGL, window closes with exit 0 |
| Hytale offline and official client | module host suite + fake client/Java/catalog/account hosts; official device-code, archive and mirror install paths; OAuth PKCE, game-session minting and process-boundary token injection; catalog dependency resolution; managed Java; instance packages | `rl hytale play --allow-launch`, `rl hytale play --online --allow-launch` | the module owns installation and never patches the client; a real client launch against the live service remains unverified |
| Deep Rock Galactic module | module host suite + fake Steam library + guest runtime suite + pak codec contract tests | `rl drg status`, `rl drg play --allow-launch` | Steam owns install and launch; the game module owns profiles, the local mod library and the plain `mods_P.pak` build through its host-trusted `drg-codec` package component; the optional `drg-mint` package is an independent provider contributing through `drg/integration@2`, not a component of `drg`; guest mode uses explicit roots, host-staged `--file` local mods through `ISelectedFileAccess` and declared mod.io origins, and `force-guest` refuses/skips DRG's host-trusted component so pak operations fail closed there |
| RimWorld module | module host suite + temporary install layout | `rl rimworld play --allow-launch` | direct native or Steam handoff; no game download |
| Valheim (recipes pack) | module host suite + fake Steam/Thunderstore | `rl recipe play valheim --allow-launch` | Steam owns install; BepInEx and packages are pack-owned |
| R.E.P.O. (recipes pack) | module host suite + fake Steam/Thunderstore | `rl recipe play repo --allow-launch` | Same recipe runtime as Valheim; direct or Steam handoff |
| Netplay admission/reconnect | sidecar state/control tests + loopback control suite | `python3 rook-modules/scripts/test-net-live.py` | live Linux host/guest through public relays: approve, echo, drop/reconnect, kick/denial; Windows CI smoke runs the same flow |
| Terraria netplay join | adapter tests with a fake launch | `rl party join CODE --launch` | adapter passes `-join host -port port` to Steam; live client unverified |
| SS14 netplay join | adapter tests with a fake redial spawn | `rl party join CODE --launch` | adapter hands `ss14://127.0.0.1:<proxy>` to the redial/play path; live client unverified |
| Space Station 14 module | module host suite + fake HTTP/processes | `rl ss14 server ADDRESS` | real server checks are opt-in; engine/content signatures are verified |
| Daemon module hot reload | published `rl` + sample package + temp profile | `./scripts/check-daemon-hot-reload.sh` | same pid across install/remove; next process sees the module |
| Steam discovery/status | fake Steam roots, Flatpak/Snap/macOS/Windows shapes + module host suite | `rl terraria status` | native Windows/macOS discovery unverified |
| Steam install/play handoff | fake Steam runner + module host suite | `rl terraria install/play --allow-launch` | Steam owns the process and exit |
| Steam Workshop item download | fake runner + settled `TMOD` fixture + module host suite | `rl terraria mods install/update --allow-launch` | does not create Steam subscriptions; real tModLoader scan is manual |
| tModLoader bootstrap | fixture runtime/log state + module host suite | `rl terraria status`, `rl doctor` | real first launch requires a fresh install |
| tModLoader mod catalog | fake HTTP catalog + module host suite | `rl terraria mods search` | third-party `tmlapis.le0n.dev`; version filter uses local assembly evidence |
| Sunrise client | fake Sunrise client/archive + module host suite | `rl sunrise play --allow-launch` | ported copies launch; server launch is preview-only |
| Steam ownership/active account | no local proof | Steam's own UI | launcher reports unknown; launch refusal is authoritative |

Known upstream failure recorded during manual work: LiteLoader 1.12.2 metadata endpoints returned
HTTP 500/404. It is an upstream availability issue, not a reason to fabricate a successful install.
