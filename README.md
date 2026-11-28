# Rook

[![CI](https://github.com/rookstudio/rook/actions/workflows/ci.yml/badge.svg)](https://github.com/rookstudio/rook/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/net-10.0-512BD4.svg)](Directory.Build.props)

The **app** half: the extension-point broker, durable product services, the CLI surface, and the
`rl` executable. The core contains no game. Official games are startup modules under `modules/`,
built here but published as separate packages; the base launcher archive never carries them.
The **SDK** half — `Re.Abi`, contract packages, and the conformance host — is
[Rook Core](https://github.com/rookstudio/rook-core), the sibling repository
at `../launcher-core/`; it never references anything here.

| Project | Kind | Purpose |
|---|---|---|
| `src/Re.Host` | internal | Extension-point broker: plugin registration, policy and trust, component migrations, diagnostics, command registry, and dispatcher. Invisible to plugins. |
| `src/Re.Cli.UiKit` | packable | Composable Spectre primitives, bounded raster previews, renderers, fallback presentation, and theme tokens. |
| `src/Re.Cli` | packable | Dynamic `Respect.CommandLine` surface over a live host, including platform and diagnostic command declarations; game declarations arrive from modules. |
| `src/Re.Cli.App` | exe (`rl`) | Platform-only composition root. Wires durable state, jobs, credentials, workflows, the daemon and module discovery; it references no game. |
| `src/Re.Modules` | internal | Host-side module loader, manifest trust verification and local deployment; the module contract itself lives in `Re.Module.Sdk`. |
| `src/Re.Module.Sdk` | packable | One-reference external module contract, conformance check and manifest stamp. |
| `src/Re.Product` | internal | Surface-neutral product command contracts, presentation helpers and daemon-submit helpers shared by modules. Games contribute shared-profile adapters here. |
| `src/Re.Sharing` | internal | Game-neutral shared profiles: portable codes, revisions, attachment custody, durable follows, feeds and synchronisation. |
| `src/Re.Application` | internal | Product workflows for reconciliation, supervised launch, background operations, progress models, and diagnostics. |
| `src/Re.Platform.Local` | internal | XDG-aware SQLite state, local jobs, and Linux Secret Service credentials. |
| `src/Re.Kernel` | internal | Neutral effect execution: journal, capabilities, realms, content store, recovery, bounded fetch, archive projection, and process supervision. |
| `src/Re.Eco.Minecraft` | internal | Minecraft ecosystem logic: plans, metadata, layout and launch assembly; no CLI or host references. |
| `src/Re.Eco.Sunrise` | internal | Sunrise ecosystem logic: direct download/install, preparation, local instances and direct launch; no CLI or host references. |
| `src/Re.Steam` | internal | Game-neutral Steam discovery: libraries, app manifests, Workshop content and client commands. |
| `src/Re.Eco.Terraria` | internal | Terraria/tModLoader Steam apps, tModLoader layout, Workshop mods and enabled state. |
| `src/Re.Eco.RimWorld` | internal | RimWorld local/GOG/Steam install discovery, About.xml and ModsConfig, load-order solver, profiles and safe mod import. |
| `src/Re.Eco.Valheim` | internal | Valheim Steam app, BepInEx loader, Thunderstore client, BepInEx profile links and mod resolution. |
| `src/Re.Accounts` | internal | Provider-neutral account records, capabilities, credential bundles, selectors and session broker. |
| `src/Re.Accounts.Microsoft` | internal | Microsoft/Xbox provider that advertises the Minecraft Java session capability. |
| `src/Re.Accounts.ElyBy` | internal | Ely.by provider that advertises the `minecraft:elyby-session` flavor. |
| `modules/Re.Module.Accounts` | module | Offline identity, durable account storage, per-consumer selection and the global `rl account` surface. |
| `modules/Re.Module.Accounts.Microsoft` | module | Optional Microsoft sign-in and refresh provider. |
| `modules/Re.Module.Accounts.ElyBy` | module | Optional Ely.by sign-in and refresh provider. |
| `modules/Re.Module.Minecraft` | module | Minecraft commands and product plugins: instances, Java, mods, packs, snapshots, status, doctor probes and daemon submits. |
| `modules/Re.Module.Sunrise` | module | Sunrise commands and product plugins: install, prepare, local instances and Play. |
| `modules/Re.Module.Terraria` | module | Steam-only Terraria/tModLoader commands, readiness and Workshop mod management. |
| `modules/Re.Module.RimWorld` | module | RimWorld status, local setup, load-order sorting, profiles and mod import without requiring Steam. |
| `modules/Re.Module.Valheim` | module | Valheim Steam status, BepInEx loader, Thunderstore mods and profile switching. |
| `modules/Re.Module.Sharing` | module | The global `rl share` surface: shared game profiles, codes, feeds and synchronisation. |

Build with `dotnet build`; warnings are errors. Test with `dotnet test`. The single authority on
green is `./gate.sh`: it gates launcher-core first, builds and tests the launcher, enforces the
zero-skip and English-only baselines, publishes the release executable, and smoke-tests it without
a system .NET runtime. The gate computes the current test totals from the runner output; a result
from an earlier source state is not a substitute for checking the current one.

Release artifact:

```bash
./gate.sh
```

The distributable is `artifacts/rl-linux-x64.tar.gz`. It contains a self-contained, single-file
Linux x86-64 `rl` executable plus the platform modules `accounts` and `sharing` under `modules/`.
Optional sign-in providers and games are separate registry packages; the base archive does not
require a system .NET runtime and contains no game.

Game modules are separate artifacts under `artifacts/game-modules/<id>-<version>.tar.gz` (and an
unpacked `<id>/` directory for inspection). Install one into the user module root:

```bash
rl module list
rl module install artifacts/game-modules/minecraft-1.0.0.tar.gz
rl status
```

The user module root is `$XDG_DATA_HOME/relauncher/user-modules` by default; replacing the
launcher bundle on upgrade leaves it untouched. The publish smoke starts the base without games,
installs every generated game package through the real package path, then creates an offline
account, cold-starts embedded native SQLite and raster support, verifies a named Minecraft instance
across processes, and generates its PNG icon.

The desktop shell and its daemon start together with one command:

```bash
scripts/desktop.sh
```

It builds the release daemon and Flutter bundle on first use, starts `relaunchd` on loopback, opens
the window and stops the daemon it started when the window closes. If a daemon is already listening,
the script attaches to it instead. To produce a self-contained Linux x64 directory and archive that
carries its own `rl` core, modules, daemon and Flutter bundle:

```bash
scripts/package-desktop.sh
```

The result is `artifacts/relauncher-desktop-linux-x64/` and its `.tar.gz`; run its `run.sh` to start.

Install the archive for the current user and start with the guided path:

```bash
scripts/install.sh artifacts/rl-linux-x64.tar.gz
rl status
rl minecraft play
```

Terraria is Steam-only and lives next to the other games:

```bash
rl terraria status
rl terraria play --allow-launch
rl terraria mods install CalamityMod --allow-sources --allow-launch
```

See `docs/terraria.md` for the Steam discovery and mod rules, and `docs/module-sdk.md` for the
external module reference and conformance check.

RimWorld works without a store: point it at a GOG or unpacked install, then sort and play.

```bash
rl rimworld setup --game-dir "$HOME/GOG Games/RimWorld"
rl rimworld status
rl rimworld mods list --all
rl rimworld mods sort --apply
rl rimworld play --allow-launch
```

See `docs/rimworld.md` for `ModsConfig.xml` preservation, profiles, local mod import and the
load-order rules.

Valheim is Steam-backed and uses the Thunderstore ecosystem with a BepInEx profile:

```bash
rl valheim status
rl valheim mods install Jotunn --allow-network --allow-write
rl valheim mods outdated --allow-network
rl valheim play --allow-launch
```

The first package install bootstraps the BepInEx loader; profiles are optional and one `rl valheim
profiles use` command switches them. See `docs/valheim.md` for the profile-link model, package
mapping and r2modman differences. The platform seams exposed by these integrations are tracked in
`docs/nonstandard-game-integration.md`.

`rl status` reports what is ready and prints the exact next command for every installed game;
`rl overview` returns accounts and every game in one snapshot (the preferred GUI first read);
`rl minecraft play` fills the gaps interactively and asks before any download or game start. See
[`docs/install.md`](docs/install.md) for requirements, XDG paths, completion and removal.

## Product surface

The shipping product path centers on accounts and named instances, with a governed version catalog,
managed Java, mods, packs, snapshots and observable background operations:

```text
rl account login offline --name NAME
rl account login microsoft|elyby
rl account list|show|use|refresh|logout|bindings ...
rl account use NAME --for minecraft|sunrise

rl minecraft instance create NAME --game-version VERSION
rl minecraft instance create NAME --game-version VERSION --loader fabric --loader-version VERSION
rl minecraft instance list|show|use|rename|delete ...
rl minecraft instance configure INSTANCE ...
rl minecraft instance plan INSTANCE
rl minecraft instance install INSTANCE --allow-sources all [--background]
rl minecraft instance launch INSTANCE --allow-launch [--account ACCOUNT]
rl minecraft instance repair INSTANCE --allow-sources all [--background]

rl minecraft version list [--loader fabric] [--minecraft VERSION] [--unsupported]
rl minecraft version show VERSION [--loader fabric]
rl minecraft version refresh --allow-sources all

rl minecraft java list
rl minecraft java select INSTANCE automatic|/absolute/path/to/java
rl minecraft java install MAJOR --allow-sources all
rl minecraft java doctor [--instance INSTANCE]

rl minecraft mod search|add|list|enable|disable|remove|update ...
rl minecraft pack inspect FILE
rl minecraft pack import FILE --instance INSTANCE --allow-sources all
rl minecraft pack export INSTANCE FILE [--format mrpack|prism|curseforge]
rl minecraft snapshot create|list|restore|delete ...
rl snapshot describe SUBJECT [--kind KIND]
rl present SUBJECT [--kind KIND]
rl contain SUBJECT [--kind KIND]
rl kinds
rl minecraft store collect [--yes]

rl sunrise status
rl sunrise install [--build TAG]
rl sunrise prepare [--build TAG] [--java-home PATH]
rl sunrise instances
rl sunrise create NAME
rl sunrise select INSTANCE
rl sunrise remove INSTANCE
rl sunrise show INSTANCE
rl sunrise play [INSTANCE] [--offline] [--username NAME] [--allow-launch]
rl sunrise versions [--available]
rl sunrise accounts
rl sunrise mods [INSTANCE]

rl daemon start|stop|status
rl ops list
rl attach OPERATION
rl doctor
```

Accounts are global; games declare the capability they need. Offline accounts are always
available. Microsoft and Ely.by are optional provider modules: Microsoft advertises
`minecraft:java-session`, Ely.by advertises `minecraft:elyby-session`, and Minecraft requests both
flavors while Sunrise requests only the Mojang flavor. A game consumes whichever compatible
provider supplied the session without owning sign-in. Provider login and refresh need network access and an available Linux
Secret Service. Production ships public device-code client ids; `RELIB_MICROSOFT_CLIENT_ID` and
`RELIB_ELYBY_CLIENT_ID` optionally override them for a deployment's own registered clients. Tokens
are stored in Secret Service behind opaque references, never in the product database. An
unavailable or locked vault fails explicitly, without a plaintext fallback. Offline accounts need
no secret. An approved online launch refreshes an expired or nearly expired credential when
necessary. `rl account use NAME --for GAME` binds a selected account per consumer; the launcher-wide
default is the fallback.

Product state is durable SQLite at `$XDG_DATA_HOME/relauncher/product.db`, defaulting to
`~/.local/share/relauncher/product.db`; configuration and cache use their corresponding XDG roots.
Named instances have identities independent of game versions, so several instances can target the
same Minecraft version. Accepted loaders are Fabric, Quilt, Forge, NeoForge and LiteLoader; every
non-vanilla creation requires an explicit loader version. `rl minecraft instance delete --yes`
removes both the durable descriptor and the instance's realm subtree; shared content-store blobs
remain until `rl minecraft store collect` reclaims those nothing else names. See the runnable
starting path in [`docs/mvp.md`](docs/mvp.md).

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

## Game modules

Games are not compiled into the launcher and are not in its archive. `rl` starts with platform
commands only, then discovers trusted startup modules from two roots: the immutable modules that
ship beside the executable, then the writable
`$XDG_DATA_HOME/relauncher/user-modules` root where separate game packages are installed.
`RL_MODULES` replaces both roots for development. Bundled modules load first; a user package with
the same id is refused by `module install` and the bundled copy wins at startup. A module manifest
names its assembly and entry point; the module owns its command root, ecosystem plugins, product
adapters, doctor probes and daemon operation kinds. This is why the surface reads
`rl minecraft ...` and `rl sunrise ...` rather than sharing a global `rl instance` namespace.

Accounts are the same kind of module, but their root is global: `modules/accounts` owns durable
identity and `rl account`, while `modules/accounts.microsoft` and `modules/accounts.elyby` are
optional providers published as registry packages. A game asks the shared broker for a capability, never for a provider type.
Removing a provider removes its sign-in path; offline accounts and unrelated games keep working.
Adding a game or provider means adding a module assembly and manifest, not editing `Re.Cli.App`,
`Re.Cli`, `Re.Application` or the kernel. Module loading is startup-only and in-process; there is no
hot unload or sandbox yet. Optional signed manifests verify the assembly digest and an ECDSA
P-256/SHA-256 signature before load, and a pinned deployment refuses unsigned packages; permissions
remain advisory. The exact limits live in [`docs/known-gaps.md`](docs/known-gaps.md).

## Official module registry

The launcher discovers games through a signed **registry index** that lives in its own repository.
The core does not contain a game list; the index routes to independently published child registries,
and each child says which modules it offers, where each package lives and which dependencies it
needs. A game can move to its own repository without a launcher change.

The default source is
`https://raw.githubusercontent.com/rookstudio/rook-registry/main/index.json`; override it with
`RL_REGISTRY` or `--registry` (an index, a child registry, or a local file):

```bash
rl module registry list
rl module registry install minecraft
rl module registry install valheim --with accounts.microsoft
rl module registry verify --registry ./index.json
```

Each index entry pins a child registry URL and whole-document SHA-256; each offer then carries its
own archive URL and whole-archive SHA-256, so official games can be published from different
repositories or static hosts. The launcher verifies the index and child signatures (under pinned
trust), downloads only the selected package, verifies the archive digest, and then runs the normal
staging/loader/trust gate. Optional modules are never pulled in implicitly; `--with` selects
them. A bundled module is never replaced by a registry package.

The official registry repository is metadata-only:
[`rook-registry`](https://github.com/rookstudio/rook-registry). It contains the signed root index,
per-publisher child registries, the canonical signing format and package-staging scripts. Game code
lives in its own repositories (`rook-minecraft`, `rook-sunrise`, `rook-terraria`, `rook-rimworld`,
`rook-valheim`); each publishes a module package and its own registry. Official non-game modules live
in `rook-modules`; community modules such as Ely.by live in `rook-community` and are never part of the
official index.

Third-party modules stay manual: `rl module install <directory|archive>` accepts a local package and
applies the same trust policy. A community registry is just another signed document readable with
`--registry`.

Sunrise is the second module. `rl` owns its installation: it downloads the
published game archive, prepares resources from Mojang's public files, manages local instances and
starts `sunrise-client` through the consented, journalled process boundary. A selected online
account in `rl` supplies a read-once session through the shared `minecraft:java-session`
capability; `--offline` uses a local player name without one. The Sunrise launcher is neither
installed nor invoked. See [`docs/sunrise.md`](docs/sunrise.md) for the data layout and
requirements.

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

The module-owned product commands are the intended product path and the GUI's declaration catalog.
The legacy subject-oriented commands remain useful for diagnostics and compatibility; they are not
the named-instance UX.

## Shared game profiles

Any installed game with a share adapter can be captured into a shared profile and sent as one
self-contained code, a `.rlshare` file, or a feed the owner republishes. The core owns the code
format, revision integrity, attachment custody, durable follow records and synchronisation; each
game adapter reuses that game's own installer. There is no launcher server: a feed is a file,
folder or static `http(s)` URL, so Syncthing, Dropbox, Nextcloud or any web host is enough.

```bash
rl share targets
rl share create "My Fabric Pack" --game eco:minecraft --name "Friday Coop"
rl share code "Friday Coop" --out FridayCoop.rlshare
rl share publish "Friday Coop" --to "$HOME/Sync/rl-profiles"

rl share preview FridayCoop.rlshare
rl share import FridayCoop.rlshare --yes --allow-sources all --follow
rl share sync
```

A followed profile applies only newer revisions; local edits stop an automatic update until
`--force`, and a failed apply keeps the previous generation. See
[`docs/sharing.md`](docs/sharing.md) for the wire format, consent model, feed transport and adapter
contract.

The Flutter desktop shell lives in [`apps/desktop`](apps/desktop). It renders the typed overview,
global accounts (offline and provider sign-in, bindings, refresh, sign-out), and one generated
workspace per installed game module. A workspace reads readiness and instances from the overview and
every action from the platform command catalog (`rl commands`), so a new game module gets its own
Minecraft-like surface without a Dart change; Minecraft and Sunrise are not special-cased in the
shell. A basic Modules page lists manifest trust, capabilities and permissions and drives
`module install/update/rollback/verify/remove` through the declared catalog; `module new` remains a
CLI authoring command. Doctor diagnostics, daemon operations
and the raw product-command runner stay global. It
talks to the Rust adapter in [`daemon`](daemon) over loopback gRPC; that adapter drives the real `rl`
core, so the desktop and CLI share durable state, downloads and the game process. Every product command is reachable from the GUI: generated module forms cover the normal
path and the command runner carries the low-level diagnostic surface without a second
implementation.
The machine contract remains documented in
[`docs/gui-contract.md`](docs/gui-contract.md): every product command keeps its flat `--json` fields
and carries an optional versioned typed `payload`. The read-only `doctor` surface and operation progress are wired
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

Third-party plugin loading still lacks isolated loading and unload. Module manifests, digest/signature
verification and local install/remove exist, but permissions are advisory until a sandbox or an
enforcement boundary exists. A sandboxed out-of-process step executor and group synthesis for
plugins installed after the command catalog is built remain separate work. Hermetic launch tests use
stub processes; real JVM and publisher-endpoint checks belong to the opt-in `./live.sh` suite, not the
ordinary gate. Remote CI still needs exact published SDK and ReLib revision pins.
See [`docs/mvp.md`](docs/mvp.md), [`docs/known-gaps.md`](docs/known-gaps.md),
[`docs/marathon-backlog.md`](docs/marathon-backlog.md), and [`docs/canon.md`](docs/canon.md).


Security boundary: [trusted extensions, not a sandbox](docs/security.md).
