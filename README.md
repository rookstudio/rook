# ROOK

Status: current · Owner: rook · Read next: [STATUS.md](STATUS.md)

[![CI](https://github.com/rookstudio/rook/actions/workflows/ci.yml/badge.svg)](https://github.com/rookstudio/rook/actions/workflows/ci.yml)
[![License: MPL-2.0](https://img.shields.io/badge/license-MPL--2.0-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/net-10.0-512BD4.svg)](Directory.Build.props)
[![Status: pre-release](https://img.shields.io/badge/status-pre--release-orange.svg)](STATUS.md)

**An open-source, modular, local-first gaming platform.** Manage games, mods, profiles and
multiplayer from one application, without a mandatory Rook account.

Rook is a host, not a game list baked into a launcher. Games, account providers and other
capabilities arrive as startup modules, so the base artifact stays game-free and each ecosystem
keeps its own behavior. The platform is the reusable machinery; `rl` is the launcher application.

**Status:** pre-release; no supported public release. Contracts are stabilizing; breaking changes
are expected. Read [`STATUS.md`](STATUS.md) before relying on compatibility.

## Start here

| I want to... | Go to |
|---|---|
| Build and run | [`docs/install.md`](docs/install.md) |
| Understand the project | [`STATUS.md`](STATUS.md), [`docs/vision.md`](docs/vision.md) |
| See supported games | [`docs/support-matrix.md`](docs/support-matrix.md) |
| Extend with a module | [`docs/module-sdk.md`](docs/module-sdk.md), [rook-devkit](https://github.com/rookstudio/rook-devkit) |
| Work on the code | [`CONTRIBUTING.md`](CONTRIBUTING.md), [`docs/README.md`](docs/README.md) |

## What Rook does

- **One game library.** Installed games, Steam titles, imported launchers and local entries in one
  `rl library` read, with favorites, categories, tags, notes, custom art and a next action.
- **Mods and instances.** Native integrations own their loader and mod lifecycle; family packs
  cover closed BepInEx/Thunderstore and MelonLoader families as data.
- **Isolated profiles.** Named launch profiles, managed Wine/Proton prefixes, runners, DXVK/VKD3D
  components and per-profile environment or arguments.
- **Multiplayer.** `RLPARTY1` invites over an iroh tunnel, TCP and UDP, optional admission,
  reconnect and a signed community relay directory. Game joins stay per-game.
- **CLI first.** `rl` is the primary, scriptable interface. The desktop shell is an early test
  surface over the same daemon, store and module loader.
- **Local-first state.** XDG-aware files, SQLite product state and Linux Secret Service credentials.
  Nothing is uploaded by default.

## Support

The support matrix separates integration level from verification level and is the only canonical
list: [`docs/support-matrix.md`](docs/support-matrix.md).

- Compiled game modules live in `rook-games`; family data packs and the catalog live in `rook-modules`.
- Minecraft is the only live-tested game. Other compiled modules are automated; generated family
  packs are unverified per game.
- Linux x86-64 CLI is the primary target. The desktop shell is early, Windows is experimental and
  macOS is unverified.

## Install

There is no supported public release yet. Build and install the current checkout in one step:

```bash
./scripts/install-local.sh
rl --version
```

The script packages the same archive `./gate.sh` publishes and installs it under
`${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli`. `--with-modules` also installs every module package
built in sibling `rook-games`/`rook-modules` checkouts. Run `./gate.sh` before a push; the packaging
and install details are in [`docs/install.md`](docs/install.md).

Game modules install into the launcher's module root and add their own command group.
`rl --help` lists the commands; `--json` returns structured output; `--no-color` removes styling.
The full surface is in [`docs/cli.md`](docs/cli.md).

## Why Rook

Managing games usually means juggling several unrelated launchers, mod managers, runtime installers
and multiplayer tools. Rook started as a personal launcher experiment: could unrelated ecosystems
share one local hub without losing their own launch paths? It grew from that into a platform.
Principles and non-goals are in [`docs/vision.md`](docs/vision.md).

## Architecture

The base launcher is the app half: extension broker, kernel, product services, CLI and desktop
transport. [`rook-core`](https://github.com/rookstudio/rook-core) owns the contract and ABI core.
A game becomes available by installing a module through a registry or a local package. See
[`docs/architecture.md`](docs/architecture.md) and [`docs/module-sdk.md`](docs/module-sdk.md).

## Security

Signatures, manifests and scoped services decide admission; they do not sandbox a module.
`RL_MODULE_TRUST_MODE=permissive` is the default and still verifies any declared digest or signature;
`pinned` requires both. Installing a module is installing an application with your user privileges.
The boundary is [`docs/security.md`](docs/security.md).

## Build from source

Prerequisites: .NET 10 SDK, Rust with `protoc`, Python 3, `jq`, `bc`, `strings`, `tar`, `sha256sum`,
`openssl`; Flutter plus X11/Wayland for the desktop package.

The build expects `rook-core` at `../rook-core` and ReLib at `../libs/ReLib`. Override `ReLibRoot`
for another layout; Respect.CommandLine is restored from NuGet at the version pinned in
`Directory.Packages.props`.

```bash
./gate.sh              # build, test, package and smoke-test rl
./workspace/verify.sh  # state, contract locks, docs check and friction
./workspace/train.sh   # every managed repository gate
```

The gate is the single authority on green. A green gate is engineering evidence, not production
readiness. [`CONTRIBUTING.md`](CONTRIBUTING.md) explains the checks.

## License

[MPL-2.0](LICENSE) for the platform, Apache-2.0 for the module contract package, and GPL-3.0-only
for `apps/desktop`. See [LICENSING.md](LICENSING.md).
