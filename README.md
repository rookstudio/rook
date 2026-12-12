# ROOK

[![CI](https://github.com/rookstudio/rook/actions/workflows/ci.yml/badge.svg)](https://github.com/rookstudio/rook/actions/workflows/ci.yml)
[![License: MPL-2.0](https://img.shields.io/badge/license-MPL--2.0-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/net-10.0-512BD4.svg)](Directory.Build.props)
[![Status: active development](https://img.shields.io/badge/status-active%20development-orange.svg)](STATUS.md)

**An open-source, modular, local-first gaming platform.** Manage games, mods, profiles and
multiplayer from one application, without a mandatory Rook account.

Rook is a host, not a game list baked into a launcher. Games, account providers and other
capabilities arrive as startup modules, so the base artifact stays game-free and each ecosystem
keeps its own behavior. The platform is the reusable machinery; `rl` is the launcher application
you install on top of it.

> **Project status: active development; no supported public release yet.** The early `1.0.0`
> artifact was withdrawn. The architecture and extension contracts are still being stabilized;
> public APIs, module contracts, storage formats and integration boundaries may change. Approval
> tests and contract locks make changes deliberate; they are not a compatibility guarantee. Read
> [`STATUS.md`](STATUS.md) for maturity.

## Start here

| I want to... | Go to |
|---|---|
| Build and run | [`docs/install.md`](docs/install.md); there is no supported downloadable release yet. |
| Understand the project | [`docs/vision.md`](docs/vision.md) and [`STATUS.md`](STATUS.md). |
| See supported games | [`docs/support-matrix.md`](docs/support-matrix.md). |
| Learn the CLI | [`docs/cli.md`](docs/cli.md). |
| Work on the code | [`CONTRIBUTING.md`](CONTRIBUTING.md) and [`docs/architecture.md`](docs/architecture.md). |
| Extend Rook with a module | [`docs/module-sdk.md`](docs/module-sdk.md) and [`docs/game-module.md`](docs/game-module.md); external module development is experimental. |
| Find known gaps | [`docs/known-gaps.md`](docs/known-gaps.md). |
| Netplay and sharing | [`docs/netplay.md`](docs/netplay.md), [`docs/sharing.md`](docs/sharing.md). |
| Security and key custody | [`docs/security.md`](docs/security.md), [`docs/key-custody.md`](docs/key-custody.md). |
| Release process | [`docs/releasing.md`](docs/releasing.md). |

## What Rook does

- **One game library.** Installed games, Steam titles, imported launchers and local entries appear
  in one `rl library` read, with favorites, categories, tags, notes, custom artwork and a next
  action for each.
- **Mods and instances.** Native integrations own their loader and mod lifecycle; family packs
  cover a closed set of BepInEx/Thunderstore and MelonLoader games as data instead of one compiled
  module per game.
- **Isolated profiles.** Named launch profiles, managed Wine/Proton prefixes, runners, DXVK/VKD3D
  components and per-profile environment or arguments.
- **Shared builds.** Portable `RLSHARE1` profile codes and feeds, with per-file review where the
  game provides a manifest. Attachments are capped at 24 MiB; worlds and large assets stay outside
  the feature.
- **Multiplayer.** `RLPARTY1` invites over an iroh tunnel, TCP and UDP, optional per-guest
  admission, reconnect and a signed community relay directory. Game joins stay per-game and are
  marked in the support matrix; no game join is live-verified yet.
- **CLI first.** `rl` is the primary, scriptable interface. The desktop shell is an early test
  surface over the same daemon, product store and module loader.
- **Local-first state.** XDG-aware files, SQLite product state and Linux Secret Service
  credentials. Nothing is uploaded by default.

## Support at a glance

Rook separates how a game is integrated from how far that integration is verified. The summary is
[`docs/support-matrix.md`](docs/support-matrix.md); `rl recipe catalog` lists every catalog entry
with its reason.

- First-party compiled modules live in `rook-games`; 316 family data packs and a 412-game catalog
  live in `rook-modules`.
- Minecraft is the only live-tested game. The other compiled modules are automated, and the
  generated family packs are unverified per game.
- Linux x86-64 CLI is the primary target. The desktop shell is an early test surface. Windows is
  experimental: native builds and CI, but no signed public release. macOS is unverified.

A catalog entry or a green CI run is not a support promise. See [`STATUS.md`](STATUS.md) and
[`docs/install.md`](docs/install.md).

## Install

There is no supported public release yet. Build the launcher from source using
[`docs/install.md`](docs/install.md); `./gate.sh` produces `artifacts/rl-linux-x64.tar.gz`, and
`scripts/install.sh` installs it for the current user.

Game modules are installed into the launcher's module root and add their own command group:

```bash
<rook>/artifacts/rl-publish/rl --version
<rook>/artifacts/rl-publish/rl status
<rook>/artifacts/rl-publish/rl module --help
```

`rl --help` lists the platform command directory; `--json` returns structured results and
`--no-color` removes styling. The full surface is in [`docs/cli.md`](docs/cli.md).

## Why Rook

Managing games often means maintaining several unrelated launchers, mod managers, runtime
installers and multiplayer tools, each with its own profile and update model. Rook started as a
personal answer to that: one launcher, for one person, as an experiment in whether different game
ecosystems could share a single local hub. The first versions were built and tested as a private
tool, not as a product.

The experiment worked: a Java install, a Steam handoff and a BepInEx family could appear in one
library while keeping separate launch paths. That made the project worth building for more people.
The constraints that made it useful — a neutral core, local state and per-ecosystem behavior — are
still the design rule. Principles and non-goals are in [`docs/vision.md`](docs/vision.md).

## A real terminal result

`rl status` puts games needing attention first, with a summary and the next action for each.

```text
rl status

Needs attention (3)
  Minecraft
    No account
    Next  rl minecraft play

  R.E.P.O.
    R.E.P.O. is installed; BepInEx is not
    Next  rl recipe loader install repo --allow-network --allow-write

  Valheim
    Valheim is installed; BepInEx is not
    Next  rl recipe loader install valheim --allow-network --allow-write
```

This is a real result from a clean profile with the Minecraft and recipes modules installed. Output
adapts to the terminal width; redirected output prints the final status only. The desktop shell
uses the same daemon and product state.

## Architecture

The base launcher is the app half: the extension-point broker, the kernel, durable product
services, the CLI and the desktop transport. The contract and ABI core is
[`rook-core`](https://github.com/rookstudio/rook-core): the ABI, contract packages and conformance
bench. The module SDK packages (`Re.Module.Contracts`, `Re.Module.Sdk`, `Re.Module.Testing`) are
built in this repository. A game becomes available by installing a module through a registry or a local package.

The component table, layering and startup/trust flow are in
[`docs/architecture.md`](docs/architecture.md); the module contract and host API generation are in
[`docs/module-sdk.md`](docs/module-sdk.md).

## Security model

Rook verifies the integrity and provenance of official packages with cryptographic signatures.
Signatures, manifests and scoped services decide admission and accidental sharing. They do not
sandbox a module.

Signature enforcement is not the default: `RL_MODULE_TRUST_MODE=permissive` loads unsigned local
modules and still verifies any digest or signature that is present. `pinned` requires a matching
digest and signature for every module. Official packages are signed and verified against the
embedded key.

Installing a third-party module is equivalent to installing an application with your current user
privileges. Only install modules from publishers you trust. The authoritative boundary is
[`docs/security.md`](docs/security.md).

## Build from source

Prerequisites: the .NET 10 SDK, Rust (`cargo`) with `protoc`, Python 3, `jq`, `bc`, `strings`,
`tar`, `sha256sum` and `openssl`. The desktop package additionally needs Flutter and an
X11/Wayland session; without Flutter the gate skips it.

The build expects `rook-core` at `../rook-core`, `Respect.CommandLine` at
`../../Respect.CommandLine` and ReLib at `../libs/ReLib`. Override `RespectRoot` or `ReLibRoot` for
another layout.

```bash
./gate.sh              # build, test, package and smoke-test rl
./workspace/verify.sh  # workspace state, contract locks and the friction register
./workspace/train.sh   # every managed repository gate; nightly and release equivalent
```

The gate is the single authority on green; a green gate is engineering evidence, not production
readiness. [`CONTRIBUTING.md`](CONTRIBUTING.md) explains the checks, and
[`workspace/README.md`](workspace/README.md) the conductor.

## Extending Rook

The module architecture and SDK are public for inspection and experimentation. External module
development is **not yet a supported workflow**: the host contract is stabilizing, breaking changes
should be expected, and there is no compatibility, migration or official-registry guarantee for
third-party modules.

Start with [`docs/module-sdk.md`](docs/module-sdk.md) and the samples under `samples/`. First-party
game integrations are the path that stabilizes the contracts; discuss a new official game before
implementing it.

## Contributing

Rook is in rapid architectural development. The most valuable contributions at this stage are
reproducible bug reports, compatibility testing, documentation fixes and reports of real-world
integration failures. Discuss new game integrations, public API changes and substantial
architectural work before starting implementation. See [`CONTRIBUTING.md`](CONTRIBUTING.md) for the
policy and the gate.

## License

[MPL-2.0](LICENSE) for the platform, Apache-2.0 for the module contract package, and
GPL-3.0-only for `apps/desktop`. See [LICENSING.md](LICENSING.md) for the path-by-path scope.
