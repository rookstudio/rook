# External integration matrix

Status: current · Owner: rook · Read next: [support-matrix.md](support-matrix.md)

Evidence behind each integration; support levels live in [`support-matrix.md`](support-matrix.md).
Hermetic = fake services and no real client. Opt-in = command outside `gate.sh`. Native/manual needs a host or account unavailable on this Linux checkout.

| Integration | Hermetic gate | Opt-in command | Status / limit |
|---|---|---|---|
| Minecraft client | stub Java harness + host suite | `./scripts/check-minecraft-live.sh artifacts/rl-publish/rl <module.tar.gz>` | installs module, game files and Temurin JVM; client reaches LWJGL and exits 0 |
| Hytale offline/official | host suite + fake client/Java/catalog/account hosts; OAuth PKCE, game-session minting, token injection, dependency resolution, managed Java | `rl hytale play --allow-launch`, `rl hytale play --online --allow-launch` | module owns install and never patches the client; real live-service launch unverified |
| Deep Rock Galactic | host suite + fake Steam + guest suite + pak codec tests | `rl drg status`, `rl drg play --allow-launch` | Steam owns install/launch; module owns profiles, local mods and `mods_P.pak` via host-trusted `drg-codec` component; `drg-mint` is a separate `drg/integration@2` provider; guest uses explicit roots, host-staged `--file` mods and mod.io origins; `force-guest` refuses the codec so pak work fails closed |
| RimWorld | host suite + temporary install | `rl rimworld play --allow-launch` | native or Steam handoff; no game download |
| Valheim (recipes) | host suite + fake Steam/Thunderstore | `rl recipe play valheim --allow-launch` | Steam owns install; BepInEx and packages are pack-owned |
| R.E.P.O. (recipes) | host suite + fake Steam/Thunderstore | `rl recipe play repo --allow-launch` | same runtime as Valheim; direct or Steam handoff |
| Netplay admission/reconnect | sidecar state/control + loopback suite | `python3 rook-modules/scripts/test-net-live.py` | live Linux host/guest via public relays; approve, echo, drop/reconnect, kick/denial; Windows CI smoke |
| Terraria netplay join | adapter + fake launch | `rl party join CODE --launch` | passes `-join host -port port` to Steam; live client unverified |
| SS14 netplay join | adapter + fake redial | `rl party join CODE --launch` | hands `ss14://127.0.0.1:<proxy>` to redial/play; live client unverified |
| Space Station 14 | host suite + fake HTTP/processes | `rl ss14 server ADDRESS` | real server checks opt-in; engine/content signatures verified |
| Daemon module hot reload | published `rl` + sample + temp profile | `./scripts/check-daemon-hot-reload.sh` | same pid across install/remove; next process sees module |
| Steam discovery/status | fake Steam roots across Flatpak/Snap/macOS/Windows + host suite | `rl terraria status` | native Windows/macOS discovery unverified |
| Steam install/play handoff | fake runner + host suite | `rl terraria install/play --allow-launch` | Steam owns process and exit |
| Steam Workshop download | fake runner + settled `TMOD` fixture + host suite | `rl terraria mods install/update --allow-launch` | no Steam subscriptions; real tModLoader scan manual |
| tModLoader bootstrap | fixture runtime/log state + host suite | `rl terraria status`, `rl doctor` | real first launch needs fresh install |
| tModLoader mod catalog | fake HTTP + host suite | `rl terraria mods search` | third-party `tmlapis.le0n.dev`; version filter uses local assembly evidence |
| Sunrise client | fake client/archive + host suite | `rl sunrise play --allow-launch` | ported copies launch; server launch preview-only |
| Steam ownership/active account | no local proof | Steam UI | launcher reports unknown; launch refusal is authoritative |

Manual-work note: LiteLoader 1.12.2 metadata endpoints returned HTTP 500/404; an upstream availability issue, not grounds for a fabricated install.
