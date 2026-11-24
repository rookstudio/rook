# Sunrise (formerly Horizon), as a second ecosystem

Sunrise is Minecraft: Java Edition 26.3 rewritten in Rust (formerly Horizon). It ships its own game archive, its own
`.smod` content and mod system, and its own prepared resources. It has no JVM and its Java mod
compatibility comes from carrying data and assets into Sunrise content mods.

`rl` owns the Sunrise installation: it downloads the published game archive, prepares its resources
from Mojang's public files, manages local instances and starts `sunrise-client` directly. The
Sunrise launcher is not installed and is not invoked.

## What rl owns

| Step | Behaviour |
|---|---|
| Install | `rl horizon install` downloads the public `sunrise-linux-x86_64.tar.gz` (or the platform's archive) from the published release, verifies its SHA-256 against `SHA256SUMS`, extracts it under the product data folder and marks the build installed. It selects by default the newest published build from the release listing; an explicit `--build TAG` uses its public download URL directly. |
| Prepare | `rl horizon prepare` reads the build's `research-lock.json`, downloads the matching Minecraft version JSON, client/server jars, libraries and asset objects from Mojang, then runs the `sunrise-prepare` tool shipped in the game archive. It downloads a Java runtime if no Java 25+ is available. |
| Instances | The default `horizon` instance and named instances live in `rl`'s own state. `rl horizon create`, `select` and `remove` manage them; their game folders hold saves, options and local content. |
| Session | A selected Microsoft account in `rl` supplies a read-once Minecraft session file. Without one, `--offline` starts the game with an offline player name and no Microsoft session. |
| Play | The kernel starts `<data>/sunrise/versions/<tag>/sunrise-client --resources <prepared>`, with `SUNRISE_HOME` and either `SUNRISE_SESSION_FILE` or `SUNRISE_PLAYER_NAME`. There is no inner launch. |
| Inspect | `present` reads local instance settings; `contain` describes the instance's game folder and seals user data; `mods` lists local `.smod`/`.smod` files. |

## Commands

```text
rl horizon status
rl horizon install [--build TAG]
rl horizon prepare [--build TAG] [--java-home PATH]
rl horizon instances
rl horizon create NAME
rl horizon select INSTANCE
rl horizon remove INSTANCE
rl horizon show INSTANCE
rl horizon play [INSTANCE] [--offline] [--username NAME] [--allow-launch]
rl horizon versions [--available]
rl horizon accounts
rl horizon mods [INSTANCE]
```

`status` shows the local installation root, installed/selected build, selected instance and which
session path Play will use. `install` and `prepare` are the only networked setup steps. `play`
describes the process by default; `--allow-launch` is the explicit consent that starts it.

## Data layout

```text
$XDG_DATA_HOME/relauncher/sunrise/
  versions/<tag>/             installed game archive
  versions/selected           selected build tag
  game/                       default instance's game folder
  instances/<id>/             named instance game folders
  cache/minecraft/<version>/  Mojang version JSON, jars, libraries and assets
  runtime/java-<major>/       managed preparation JDK, when downloaded
  instances.json              local instance list
```

Installed builds and game folders are durable. The Minecraft cache is rebuildable; deleting it
makes the next `prepare` download the missing files again.

## Requirements and limits

- Network access for install/prepare; preparation downloads roughly 1.2 GB and the archive is about
  78 MB.
- A Vulkan-capable Linux system for the game.
- Online Play needs a Microsoft account that owns Minecraft: Java Edition, selected through
  `rl account`. Offline Play needs no account and is single-player only.
- Ported modpack instances (`port`/`pack`) are not supported by the local installer yet; their mod
  projection is not implemented.
- The installer verifies the archive's published SHA-256. Mojang files are verified against their
  SHA-1 hashes from the version JSON and asset index.
- `rl` does not claim Sunrise snapshots, modpack porting or a graphical launcher.

## What is not claimed

Sunrise's own launcher remains a different product. `rl` does not read its account store, its
instances or its JSON contract. A person who already has a Sunrise launcher installation can keep
using it; `rl` uses its own `relauncher/sunrise` tree.
