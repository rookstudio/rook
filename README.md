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
| `src/Re.Cli.UiKit` | packable | Composable Spectre primitives, renderers, fallback presentation, and theme tokens. |
| `src/Re.Cli` | packable | Dynamic `Respect.CommandLine` surface over a live host, including product and diagnostic command declarations. |
| `src/Re.Cli.App` | exe (`rl`) | Production composition root. Wires durable product state, jobs, credentials, Minecraft accounts and instances, workflows, and the shipping plugins; samples are not included. |
| `src/Re.Application` | internal | Product workflows for reconciliation, supervised launch, progress models, and diagnostics. |
| `src/Re.Platform.Local` | internal | XDG-aware SQLite state, local jobs, and Linux Secret Service credentials. |
| `src/Re.Kernel` | internal | Neutral effect execution: journal, capabilities, realms, content store, recovery, bounded fetch, archive projection, and process supervision. |
| `src/Re.Eco.Minecraft` | internal | Named Vanilla/Fabric instances, Minecraft metadata and installation layout, and the adapter that lets ReLib hand its assembled launch to the neutral process boundary. |
| `src/Re.Accounts.Minecraft` | internal | Offline and Microsoft Minecraft accounts, durable selection, credential references, and refresh orchestration. |

Build with `dotnet build`; warnings are errors. Test with `dotnet test`. The single authority on
green is `./gate.sh`: it gates launcher-core first, builds and tests the launcher, enforces the
zero-skip and English-only baselines, publishes the release executable, and smoke-tests it without
a system .NET runtime. The prior green baseline — the last completed full gate before the current
in-flight source changes — proved launcher-core 17 passed and launcher 533 passed, with 0 skipped,
then passed the publish smoke. It is not a claim that the current concurrently changing tree has
completed that gate. Avoid maintaining a per-assembly total here; the gate computes the current
aggregate from the runner output.

Release artifact:

```bash
./gate.sh
```

The distributable is `artifacts/rl-linux-x64.tar.gz`. It contains one self-contained, single-file
Linux x86-64 executable named `rl` and preserves its executable mode. It does not require a system
.NET runtime. The publish smoke cold-starts its embedded native SQLite support and verifies that a
named instance survives across processes.

## Product surface

The shipping product path centers on accounts and named instances, with read-only version catalog
and installed-runtime Java tools:

```text
rl account login offline --name NAME
rl account login microsoft
rl account list|show|use|refresh|logout ...

rl instance create NAME --game-version VERSION
rl instance create NAME --game-version VERSION --loader fabric --loader-version VERSION
rl instance list|show|use|rename|delete ...
rl instance plan INSTANCE
rl instance install INSTANCE --allow-sources all
rl instance launch INSTANCE --allow-launch [--account ACCOUNT]
rl instance repair INSTANCE --allow-sources all

rl version list [--loader fabric] [--unsupported]
rl version show VERSION [--loader fabric]

rl java list
rl java select INSTANCE automatic|/absolute/path/to/java
rl java install INSTANCE --allow-sources all
rl java doctor [--instance INSTANCE]

rl mod search|add|list|enable|disable|remove|update ...
rl pack inspect FILE
rl pack import FILE --instance INSTANCE --allow-sources all
rl pack export INSTANCE FILE

rl doctor
```

Microsoft login and refresh require `RELIB_MICROSOFT_CLIENT_ID`, network access, and an available
Linux Secret Service. Tokens are stored there behind opaque references; they are not written to the
product database. Without that configuration, Microsoft commands fail explicitly rather than
silently falling back. Offline accounts need no secret.

Product state is durable SQLite at `$XDG_DATA_HOME/relauncher/product.db`, defaulting to
`~/.local/share/relauncher/product.db`; configuration and cache use their corresponding XDG roots.
Named instances have identities independent of game versions, so multiple Vanilla or Fabric
instances may target the same Minecraft version. Fabric creation requires an explicit loader
version.

Installation is reconciliation over declared source consent. Launch command assembly remains owned
by ReLib; the kernel supervises only the final neutral process request, records its durable intent and
outcome, bounds and censors output, and terminates the process tree on cancellation.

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
There is no promised desktop GUI. Mod management, modpack inspection/import/export, managed Java
installation, and the read-only `doctor` surface are registered operations. The catalog surface
stays read-only: `version refresh` is not registered. An mrpack that carries `overrides/` is
refused by both import and export rather than imported without them, because no step of this
platform admits a file the person already holds; the remaining gaps are listed in
[`docs/known-gaps.md`](docs/known-gaps.md).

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
unload. Repository discovery and installer UX beyond instance reconciliation remain ahead, as does
group synthesis for plugins installed after the command catalog is built. Product-wide doctor and
operation progress models exist below the surface but are not yet wired into production commands.
See [`docs/known-gaps.md`](docs/known-gaps.md) and [`docs/canon.md`](docs/canon.md).
