# ReLauncherEx — launcher

[![CI](https://github.com/ReLauncherMC/ReLauncherEx/actions/workflows/ci.yml/badge.svg)](https://github.com/ReLauncherMC/ReLauncherEx/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/net-10.0-512BD4.svg)](Directory.Build.props)

The **app** half: the extension-point broker, durable product services, the CLI surface, and the
`rl` executable. The **SDK** half — `Re.Abi`, contract packages, and the conformance host — is
[ReLauncherEx.Core](https://github.com/ReLauncherMC/ReLauncherEx.Core), the sibling repository
at `../launcher-core/`; it never references anything here.

| Project | Kind | Purpose |
|---|---|---|
| `src/Re.Host` | internal | Extension-point broker: plugin registration, policy and trust, component migrations, diagnostics, command registry, and dispatcher. Invisible to plugins. |
| `src/Re.Cli.UiKit` | packable | Composable Spectre primitives, bounded raster previews, renderers, fallback presentation, and theme tokens. |
| `src/Re.Cli` | packable | Dynamic `Respect.CommandLine` surface over a live host, including product and diagnostic command declarations. |
| `src/Re.Cli.App` | exe (`rl`) | Production composition root. Wires durable product state, jobs, credentials, Minecraft accounts and instances, the separate Sunrise surface, workflows, and the shipping plugins; samples are not included. |
| `src/Re.Application` | internal | Product workflows for reconciliation, supervised launch, background operations, progress models, and diagnostics. |
| `src/Re.Platform.Local` | internal | XDG-aware SQLite state, local jobs, and Linux Secret Service credentials. |
| `src/Re.Kernel` | internal | Neutral effect execution: journal, capabilities, realms, content store, recovery, bounded fetch, archive projection, and process supervision. |
| `src/Re.Eco.Minecraft` | internal | Named instances, loader and mod generations, pack formats, Minecraft metadata and installation layout, and the adapter from ReLib launch assembly to the neutral process boundary. |
| `src/Re.Eco.Horizon` | internal | A second real ecosystem: direct download/install, public-file preparation, local instances, offline profiles and direct `sunrise-client` launch through the neutral process boundary. |
| `src/Re.Accounts.Minecraft` | internal | Offline, Microsoft and Ely.by accounts, durable selection, credential references, and refresh orchestration. |

Build with `dotnet build`; warnings are errors. Test with `dotnet test`. The single authority on
green is `./gate.sh`: it gates launcher-core first, builds and tests the launcher, enforces the
zero-skip and English-only baselines, publishes the release executable, and smoke-tests it without
a system .NET runtime. The gate computes the current test totals from the runner output; a result
from an earlier source state is not a substitute for checking the current one.

Release artifact:

```bash
./gate.sh
```

The distributable is `artifacts/rl-linux-x64.tar.gz`. It contains one self-contained, single-file
Linux x86-64 executable named `rl` and preserves its executable mode. It does not require a system
.NET runtime. The publish smoke cold-starts embedded native SQLite and raster support, verifies
that a named instance survives across processes, and generates its PNG icon.

## Product surface

The shipping product path centers on accounts and named instances, with a governed version catalog,
managed Java, mods, packs, snapshots and observable background operations:

```text
rl account login offline --name NAME
rl account login microsoft|elyby
rl account list|show|use|refresh|logout ...

rl instance create NAME --game-version VERSION
rl instance create NAME --game-version VERSION --loader fabric --loader-version VERSION
rl instance list|show|use|rename|delete ...
rl instance configure INSTANCE ...
rl instance plan INSTANCE
rl instance install INSTANCE --allow-sources all [--background]
rl instance launch INSTANCE --allow-launch [--account ACCOUNT]
rl instance repair INSTANCE --allow-sources all [--background]

rl version list [--loader fabric] [--minecraft VERSION] [--unsupported]
rl version show VERSION [--loader fabric]
rl version refresh --allow-sources all

rl java list
rl java select INSTANCE automatic|/absolute/path/to/java
rl java install MAJOR --allow-sources all
rl java doctor [--instance INSTANCE]

rl mod search|add|list|enable|disable|remove|update ...
rl pack inspect FILE
rl pack import FILE --instance INSTANCE --allow-sources all
rl pack export INSTANCE FILE [--format mrpack|prism|curseforge]
rl snapshot create|list|restore|delete ...
rl snapshot describe SUBJECT [--kind KIND]
rl present SUBJECT [--kind KIND]
rl contain SUBJECT [--kind KIND]
rl kinds
rl store collect [--yes]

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

rl daemon start|stop|status
rl ops list
rl attach OPERATION
rl doctor
```

Microsoft and Ely.by login and refresh need network access and an available Linux Secret Service.
Production ships public device-code client ids; `RELIB_MICROSOFT_CLIENT_ID` and
`RELIB_ELYBY_CLIENT_ID` optionally override them for a deployment's own registered clients. Tokens
are stored in Secret Service behind opaque references, never in the product database. An
unavailable or locked vault fails explicitly, without a plaintext fallback. Offline accounts need no
secret. An approved online launch refreshes an expired or nearly expired credential when necessary.

Product state is durable SQLite at `$XDG_DATA_HOME/relauncher/product.db`, defaulting to
`~/.local/share/relauncher/product.db`; configuration and cache use their corresponding XDG roots.
Named instances have identities independent of game versions, so several instances can target the
same Minecraft version. Accepted loaders are Fabric, Quilt, Forge, NeoForge and LiteLoader; every
non-vanilla creation requires an explicit loader version. `instance delete --yes` removes both the
durable descriptor and the instance's realm subtree; shared content-store blobs remain until
`store collect` reclaims those nothing else names. See the runnable starting path in
[`docs/mvp.md`](docs/mvp.md).

Installation is reconciliation over declared source consent. Launch command assembly remains owned
by ReLib; the kernel supervises the final neutral process request, records its durable intent and
outcome, bounds and censors output, and terminates the process tree on cancellation. Supported
`--background` operations run in the daemon; `attach` replays their history and tails progress.
After a daemon crash, interrupted work is surfaced as `recoveryrequired`, not silently resumed from
the middle of reconciliation.

`version refresh` stores a governed catalog. Subsequent version listings read it without network
access until another refresh; before the first refresh, listings fall back to the live source.
Loader listings read that catalog once for the whole command rather than once per Minecraft
version, one row per loader release, with its declared compatibility (`all versions` for a
game-version-independent loader). `--minecraft VERSION` narrows the list to releases compatible with
one game version. Pack inspection, import and export support mrpack, Prism and CurseForge formats. CurseForge
metadata resolution requires `RELIB_CURSEFORGE_API_KEY` and explicit source consent. Publisher-owned
overrides can be restored by repair from the content store; user-owned files remain protected by
consent and storage seals. `mod add --mod-version` pins one provider file or version number and keeps
that pin through enable/disable until an explicit update. The detailed limits live in
[`docs/known-gaps.md`](docs/known-gaps.md).

`present` asks an ecosystem to describe its settings as data, `contain` shows the writable roots and
sealed subtrees an operation may touch, and `kinds` lists every subject kind with its verb claims and
whether its ecosystem describes storage. A kind that does not claim a verb is never offered on that
verb's surface, and an ambiguous set always requires `--kind` rather than picking by registration
order.

Sunrise (formerly Horizon) is the second real ecosystem behind those verbs. `rl` owns its installation: it downloads
the published game archive, prepares resources from Mojang's public files, manages local instances
and starts `sunrise-client` through the consented, journalled process boundary. A selected Microsoft
account in `rl` supplies a read-once session; `--offline` uses a local player name without one. The
Sunrise launcher is neither installed nor invoked. See [`docs/horizon.md`](docs/horizon.md) for the
data layout and requirements.

The executable also retains the lower-level diagnostic and compatibility surface:

```text
rl game
rl game select GAME_ID
rl plugin list
rl plan show SUBJECT --kind KIND
rl plan apply SUBJECT --kind KIND --allow-sources all
rl launch SUBJECT --kind KIND --allow-launch --identity NAME
rl journal show [--tail N]
rl kernel recover
rl completion bash|zsh|fish|powershell
```

The product instance commands are the intended pre-GUI trajectory. The legacy subject-oriented
commands remain useful for diagnostics and compatibility; they are not the named-instance UX.
There is no promised desktop GUI. The read-only `doctor` surface and operation progress are wired
into production, alongside the content and runtime operations above.

Global options are `--help`, `--version`, `--json`, and `--no-color`. Exit codes are 0 for success,
1 for an executed failure, 2 for an invalid command line, and 130 for interruption. `--json` uses a
framework envelope whose `data` member contains the command result and whose `diagnostics` member
contains failures. Parser and usage diagnostics go to standard error; a handler-only diagnostic may
appear solely in that JSON envelope, as recorded in `docs/known-gaps.md`.

## Respect.CommandLine

Parsing, routing, help, exit codes, and completion come from
[Respect.CommandLine](https://github.com/Hoxiee/Respect.CommandLine), consumed by project reference
through the overridable `RespectRoot` property. Commands are data, and plugin declarations can add
them without the CLI knowing their implementation. Rendering stays in `Re.Cli.UiKit`.

`Re.Cli` is packable but currently reaches Respect through cross-repository project references.
Before publishing that library, those references must become matching package references. The
self-contained `rl` executable has its separate, gated shipping path.

## Deferred surface

Third-party plugin loading still lacks manifests, signature verification, isolated loading, and
unload. A sandboxed out-of-process step executor and group synthesis for plugins installed after the
command catalog is built remain separate work. Hermetic launch tests use stub processes; real JVM
and publisher-endpoint checks belong to the opt-in `./live.sh` suite, not the ordinary gate. Remote CI
still needs exact published SDK and ReLib revision pins.
See [`docs/mvp.md`](docs/mvp.md), [`docs/known-gaps.md`](docs/known-gaps.md), and
[`docs/canon.md`](docs/canon.md).
