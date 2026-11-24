# Horizon, as a second ecosystem

Horizon is Minecraft: Java Edition 26.3 rewritten in Rust. It ships its own launcher, its own
`.hmod` content and mod system, its own prepared resources and its own Microsoft sign-in. It has no
JVM and its Java mod compatibility comes from carrying data and assets into Horizon content mods.

That makes it the first real second ecosystem for this platform, and it is integrated separately
from Minecraft rather than hidden behind the Minecraft commands.

## What is integrated

The `Re.Eco.Horizon` plugin declares the subject kind `eco:horizon/instance` and contributes only
the verbs it can keep:

| Verb | Behaviour |
|---|---|
| `present` | Reads a Horizon instance's name, kind, folder, pinned build, group, icon, play time and Java settings when the instance is a Minecraft: Java Edition one. Every field is read-only. |
| `contain` | Describes the instance's game folder as the owned root and seals `saves`, `screenshots`, `resourcepacks`, `shaderpacks`, `options.txt`, `horizon-mods` and `horizon-native-mods`. |
| `launch` | Starts the installed `<versions>/<tag>/horizon-client` binary directly, with `--resources`, through the kernel's journalled process boundary after the ordinary launch consent. It is not an inner `horizon-launcher play`. |

There is deliberately no `plan` for Horizon. Horizon's launcher owns installation, preparation and
updates; re-deriving those effects inside this platform would duplicate another launcher's contract
and risk two sources of truth. `snapshot` coverage is likewise not claimed yet.

## The `rl horizon` surface

```text
rl horizon status
rl horizon instances
rl horizon show INSTANCE
rl horizon play [INSTANCE] [--allow-launch]
rl horizon versions [--available]
rl horizon accounts
rl horizon mods [INSTANCE]
```

`status` reports the launcher path and version, the selected instance and build, the signed-in
account, whether that account owns Minecraft: Java Edition, and the next step when it does not.
`instances`, `show`, `versions`, `accounts` and `mods` are read-only. `play` describes the game
process by default; `--allow-launch` is the explicit consent that starts it.

The commands read Horizon's own public terminal JSON (`horizon-launcher ... --json`). No account
token crosses the adapter: `accounts` shows names, UUIDs, selection and the launcher's own
authentication state only. Reads set `HORIZON_LAUNCHER_NO_SELF_UPDATE=1`, so asking for status
cannot replace the launcher binary underneath the command.

## How direct Play gets its files

The play path resolves the installed layout Horizon leaves behind:

- `HORIZON_LAUNCHER_HOME/versions/<tag>/horizon-client` is the process the kernel starts.
- `.installed` proves the version is complete; `research-lock.json` names the prepared Minecraft
  version; `.local/horizon-client/<minecraft>/horizon-resources.json` proves preparation ran.
- A native build's `native-mods.json` names its base version, whose prepared resources it reads
  while running its own binary.
- A selected **Microsoft** account in `rl` supplies the game session itself: `rl` writes the
  session JSON with owner-only permissions, passes its path as `HORIZON_SESSION_FILE`, and deletes
  it after the process exits. No Horizon launcher is invoked for Play in this case.
- Otherwise, if a Horizon launcher account is signed in and owns Java Edition, `rl` asks only for
  `account session <uuid> --json` and passes the read-once file it returns. The launcher does not
  start the game. Ely.by and offline accounts do not apply to Horizon.

The process is started with the instance's game folder as its working directory and with
`--resources <prepared folder>`. The kernel owns that process and its exit; there is no second
launcher in the path.

## Requirements and discovery

- Install the Horizon launcher from <https://playhorizon.dev/>.
- Put `horizon-launcher` on `PATH`, or set `HORIZON_LAUNCHER_BIN` to its executable.
- Install and prepare a build first: `horizon-launcher install latest` and
  `horizon-launcher prepare`.
- Horizon itself needs a Minecraft: Java Edition 26.3 installation that has been started once, and
  a Microsoft account that owns Java Edition. Select that account in `rl` (recommended) or sign in
  through `horizon-launcher account sign-in`. The adapter does not download or prepare Minecraft
  for Horizon.

## What stays with Horizon

Installation, preparation, Microsoft sign-in, mod browsing, native-mod compilation, modpacks,
server hosting and screenshots all remain `horizon-launcher` commands. That is not a temporary
hole: Horizon's launcher already owns those effects, and a second implementation here would not be
a platform improvement. `rl horizon` makes Horizon instances visible to the platform's generic
inspection and launch surfaces and gives a stable, scriptable status path around them.

The direct Play currently covers `default` and `own` Horizon instances. A `port` or `pack` instance
needs Horizon's launcher to project its carried mods and profile, so `rl` refuses it rather than
starting a game without its content.

The honest launch caveat is shown on every `play`: the kernel supervises the game process itself,
not every helper it may spawn. When the session comes from the selected `rl` account, no Horizon
launcher process is part of Play at all. When it comes from Horizon's account store, the launcher is
only a credential renewal helper and still never starts the game.

## Generic examples

```bash
rl kinds
rl present demo --kind eco:horizon/instance
rl contain demo --kind eco:horizon/instance
rl launch demo --kind eco:horizon/instance --allow-launch
```

With both ecosystems installed, a bare `present`, `contain` or `launch` that could match both
requires `--kind`; the platform never picks by registration order.
