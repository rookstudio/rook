# External integration matrix

Hermetic gate = fake services and no real game client. Opt-in = a command outside `gate.sh`.
Native/manual = requires a host or account this Linux checkout cannot provide. The former
top-level live-test opt-in harness has been removed; every opt-in row below names a script or
command that still exists in this checkout.

| Integration | Hermetic gate | Opt-in command | Status / known limit |
|---|---|---|---|
| Minecraft client journey | stub Java/command harness | `./scripts/check-minecraft-live.sh` | real Temurin fetch, client reaches LWJGL, window closes with exit 0 |
| Daemon module hot reload | published `rl` + sample package + temp profile | `./scripts/check-daemon-hot-reload.sh` | same pid across install/remove; next process sees the module |
| Steam discovery/status | fake Steam roots, Flatpak/Snap/macOS/Windows shapes | `rl terraria status` | native Windows/macOS discovery unverified |
| Steam install/play handoff | fake Steam runner | `rl terraria install/play --allow-launch` | Steam owns the process and exit |
| Steam Workshop item download | fake runner + settled `TMOD` fixture | `rl terraria mods install/update --allow-launch` | does not create Steam subscriptions; real tModLoader scan is manual |
| tModLoader bootstrap | fixture runtime/log state | `rl terraria status`, `rl doctor` | real first launch requires a fresh install |
| tModLoader mod catalog | fake HTTP catalog | `rl terraria mods search` | third-party `tmlapis.le0n.dev`; version filter uses local assembly evidence |
| Sunrise client | fake Sunrise client/archive | `rl sunrise play --allow-launch` | ported copies launch; server launch is preview-only |
| Steam ownership/active account | no local proof | Steam's own UI | launcher reports unknown; launch refusal is authoritative |

Known upstream failure recorded during manual work: LiteLoader 1.12.2 metadata endpoints returned
HTTP 500/404. It is an upstream availability issue, not a reason to fabricate a successful install.
