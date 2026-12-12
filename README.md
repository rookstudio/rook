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

> **Project status: active development.** Public releases exist and the tested first-party paths
> work, but the platform architecture and extension contracts are still being stabilized. Public
> APIs, module contracts, storage formats and integration boundaries may change between releases.
> Approval tests and contract locks make changes deliberate; they are not a long-term compatibility
> guarantee. Read [`STATUS.md`](STATUS.md) for the current maturity, platform and compatibility
> position.

**[Download the latest release](https://github.com/rookstudio/rook/releases/latest)** ·
[Install](docs/install.md) · [Supported games](docs/support-matrix.md) ·
[Why Rook](#why-rook) · [Build from source](#build-from-source) ·
[Extend](docs/module-sdk.md)

## Start here

| I want to... | Go to |
|---|---|
| Play | [Download the latest release](https://github.com/rookstudio/rook/releases/latest), then [`docs/install.md`](docs/install.md). |
| Build or hack on Rook | [`CONTRIBUTING.md`](CONTRIBUTING.md) and [`docs/architecture.md`](docs/architecture.md). |
| Extend Rook with a module | [`docs/module-sdk.md`](docs/module-sdk.md); read the experimental-status caveat in [`STATUS.md`](STATUS.md) first. |

## What Rook does

- **One game library.** Installed games, Steam titles, imported launchers and local entries appear
  in one `rl library` read, with favorite/hidden/categories/tags/notes/custom artwork and the next
  action for each. A game keeps its own instances, accounts, content and launch command; a local
  recipe launches through the shared `LaunchWorkflow`.
- **Mods and instances.** Native integrations own their loader and mod lifecycle; family packs
  cover a closed set of BepInEx/Thunderstore and MelonLoader games with data instead of a compiled
  module per game.
- **Isolated profiles.** Named launch profiles, managed Wine/Proton prefixes, runners, DXVK/VKD3D
  components and per-profile environment or arguments.
- **Shared builds.** Portable `RLSHARE1` profile codes and feeds, with per-file review where the
  game provides a manifest. Shared attachments are capped at 24 MiB; worlds and large asset packs
  stay outside the feature.
- **Multiplayer.** `RLPARTY1` invites over an iroh tunnel, TCP and UDP, optional per-guest
  admission, reconnect and a signed community relay directory. Live game joins remain per-game and
  are marked in the support matrix; no game join is live-verified yet.
- **One command-line surface, one early shell.** The scriptable terminal CLI (`rl`) is the primary
  and supported interface. The desktop shell is an early test surface over the same daemon, product
  store and module loader.
- **Local-first state.** XDG-aware files, SQLite product state and Linux Secret Service
  credentials. Nothing is uploaded by default.

## Who it is for

| Audience | What Rook is today |
|---|---|
| Player | A multi-ecosystem launcher and mod manager for the games listed in the support matrix. |
| Advanced user | A local, scriptable environment with a CLI, JSON output and recoverable operations. |
| Module developer | A public module SDK and host contract that are still being stabilized. |
| Contributor | An early-stage platform with a working product and many recorded gaps. |

## Supported games and platforms

Support is two different questions: how a game is integrated, and how far that integration has been
verified. Rook uses five integration levels — native module, family data pack, external launcher,
library only and catalog only — and three verification levels — live-tested, automated and
unverified. The summary is [`docs/support-matrix.md`](docs/support-matrix.md); `rl recipe catalog`
lists every catalog game and its reason.

| Level | Meaning |
|---|---|
| Native integration | A dedicated first-party module with its own commands, install or launch path and tests. |
| Family integration | A signed data pack for a closed BepInEx/Thunderstore or MelonLoader family, executed by the shared `recipes` runtime. |
| External launcher | Rook organizes the entry and hands install, update and launch to Steam or another client. |
| Library only | Rook imports or records a launch recipe and metadata; it does not own the game files. |
| Catalog only | Rook knows the game in the recipes catalog but has no data pack and no compiled module for it. |

On this line there are **7 compiled game modules** in `rook-games`, **316 family packs** (314
generated plus curated Valheim and R.E.P.O.) and a **412-game catalog**. Only Minecraft is
Live-tested; the other six compiled modules are Automated; 314 of the 316 family packs are
Unverified per game. A catalog entry is not a promise that the game can be installed; the
[`support matrix`](docs/support-matrix.md) carries the per-level detail.

| Platform | Status |
|---|---|
| Linux x86-64 CLI | Primary release target, built and gated. |
| Linux x86-64 desktop | Early test surface, not a finished GUI; packaged when Flutter is available. |
| Windows x86-64 | Experimental: native builds, full CI suite, daemon contract and a per-user installer package; no signed public release or full live game journey. |
| macOS | Unverified; no native build or start claim. |

A build or a green CI run is not the same claim as a supported end-user platform. See
[`STATUS.md`](STATUS.md) and [`docs/install.md`](docs/install.md).

## Install

The primary distribution is a self-contained Linux x86-64 archive. It needs no system .NET runtime
and contains no game; games are separate startup modules, and official packages are signed.

```bash
# Fresh install. Download the archive, checksum list and signature from the latest release, then:
base=https://github.com/rookstudio/rook/releases/latest/download
curl -fLO "$base/rl-linux-x64.tar.gz"
curl -fLO "$base/SHA256SUMS"
curl -fLO "$base/SHA256SUMS.sig"
sha256sum --ignore-missing -c SHA256SUMS

# Manual install into the same root the installer and updater manage:
cli_root="${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli"
mkdir -p "$cli_root" "$HOME/.local/bin"
tar -xzf rl-linux-x64.tar.gz -C "$cli_root"
ln -sfn "$cli_root/rl" "$HOME/.local/bin/rl"
export PATH="$HOME/.local/bin:$PATH"
rl --version
rl status
```

The manual path verifies the archive digest. For a signature-verified install, use the installer
from the matching release tag; it verifies `SHA256SUMS.sig` against the embedded release key and
stages the tree atomically:

```bash
# Replace <release-tag> with the tag of the release you downloaded.
git clone --branch <release-tag> --depth 1 https://github.com/rookstudio/rook.git
./rook/scripts/install.sh rl-linux-x64.tar.gz
```

The release archive does not contain the installer. Use `rl update apply` for upgrades, not this
block. Keep the bundled `modules/` directory beside the executable; a copied lone binary is not a
complete install. The full installer, checksum and signature path, desktop bundle and update
commands are in [`docs/install.md`](docs/install.md).

Windows builds a per-user package and Inno Setup installer from source:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package-windows.ps1 -CompileInstaller
```

The installer writes to `%LOCALAPPDATA%\Programs\Rook`, keeps product state under
`%LOCALAPPDATA%\rook`, and supports the in-app `/WAITPID` + `/RELAUNCH` update contract. A signed
public Windows release is still pending; see [`docs/install.md`](docs/install.md#windows-package).

Install a game module, then ask what is missing:

```bash
rl module registry install minecraft
rl status
rl minecraft play
```

`rl --help` lists the platform command directory; a game adds its own group when its module is
installed. `--json` returns the structured result and `--no-color` removes styling. The full
surface is in [`docs/cli.md`](docs/cli.md).

## Why Rook

Managing games often means maintaining several unrelated launchers, mod managers, runtime
installers and multiplayer tools. Rook explores a shared, local-first platform that preserves each
game's requirements instead of forcing every game into one launcher model.

The platform provides reusable mechanisms for installation, content management, profiles, accounts,
process supervision and networking. Games retain their own behavior. A Minecraft instance, a
Steam-owned game and a BepInEx family pack can share the same library and daemon without sharing a
launch path.

Rook is not trying to replace Steam, GOG, Prism Launcher or Lutris. It wants to be the layer that
organizes them locally and makes the pieces cooperate. The principles and explicit non-goals are in
[`docs/vision.md`](docs/vision.md).

## A real terminal result

The CLI is not a mockup. `rl status` puts games needing attention first, with a summary and the next
action for each; ready games and external stores follow.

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

Output is rendered for terminals of different widths; redirected output prints its final status
only. The desktop shell uses the same daemon and product state.

**Interface status.** The CLI is the supported interface today. The desktop shell is an early test
surface, not a finished GUI; screenshots are intentionally omitted until it is ready for a public
walkthrough. The terminal output above is a real result from a clean profile with the Minecraft and
recipes modules installed.

## Architecture

The base launcher is the app half: the extension-point broker, the kernel, durable product
services, the CLI and the desktop transport. The contract and ABI core is
[`rook-core`](https://github.com/rookstudio/rook-core): the ABI, contract packages and conformance
bench. The module SDK packages (`Re.Module.Contracts`, `Re.Module.Sdk`) are built in this
repository. The base artifact contains no game module, game command group or
game-specific branch. A game becomes available by installing a module; a module is discovered
through a registry or a local package.

The component table, layering and startup/trust flow are in
[`docs/architecture.md`](docs/architecture.md). The module contract and host API generation are in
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
`tar`, `sha256sum` and `openssl` for the gates. The desktop shell additionally needs Flutter and an
X11/Wayland session; without Flutter the launcher gate skips the desktop package step.

This repository expects `rook-core` at `../rook-core` and `Respect.CommandLine`
([repository](https://github.com/Hoxiee/Respect.CommandLine)) at `../../Respect.CommandLine`.
Override `RespectRoot` for another Respect layout; the launcher references `rook-core` as a fixed
sibling. Game and module builds additionally use ReLib at `../libs/ReLib` (`ReLibRoot`). The gate
hard-fails without `rook-core`, and `--app-only` still needs `Respect.CommandLine` for the project
reference. [`CONTRIBUTING.md`](CONTRIBUTING.md) lists the properties.

```bash
./gate.sh
```

The gate is the single authority on green. It gates Rook Core, builds and tests the launcher,
enforces the skip, English-only and per-assembly baselines, publishes the self-contained
`rl-linux-x64.tar.gz` and smoke-tests it without a system .NET runtime. It is also the release build.
A normal gate does not publish and does not sign with the release keys.

A green gate is engineering evidence, not a production-readiness claim. The four project-maturity
levels (build, contract, integration and production readiness) are defined in
[`STATUS.md`](STATUS.md).

Cross-repository work uses the workspace conductor:

```bash
./workspace/verify.sh     # state, contract locks and downstream consumers; seconds
./workspace/verify.sh --repo rook --allow-dirty  # state scoped to one repo while siblings are dirty
./workspace/train.sh      # every managed repository gate; nightly and release equivalent
```

`--repo` scopes only the state check; contract locks and the friction register stay workspace-wide.
A scoped run is a local check, not a release or workspace green claim.

The workspace rules, sibling checkouts and gates are in [`CONTRIBUTING.md`](CONTRIBUTING.md) and
[`workspace/README.md`](workspace/README.md).

## Extending Rook

The module architecture and SDK are public for inspection and experimentation. External module
development is **not yet a supported workflow**: the host contract is stabilizing, breaking changes
should be expected, and there is no compatibility, migration or official-registry guarantee for
third-party modules.

Start with [`docs/module-sdk.md`](docs/module-sdk.md), the minimal sample under
`samples/Re.Sample.ExternalModule/` and the game-shaped sample under `samples/Re.Sample.Game/`.
First-party game integrations are the path that stabilizes the contracts; discuss a new official
game before implementing it.

## Documentation

| Question | Document |
|---|---|
| Project maturity and version meaning | [`STATUS.md`](STATUS.md) |
| Install, checksums and updates | [`docs/install.md`](docs/install.md) |
| CLI usage and output rules | [`docs/cli.md`](docs/cli.md) |
| Game and platform support | [`docs/support-matrix.md`](docs/support-matrix.md) |
| Architecture and components | [`docs/architecture.md`](docs/architecture.md) |
| Vision and non-goals | [`docs/vision.md`](docs/vision.md) |
| Known gaps and unverified paths | [`docs/known-gaps.md`](docs/known-gaps.md) |
| Integration evidence | [`docs/integration-matrix.md`](docs/integration-matrix.md) |
| Module SDK | [`docs/module-sdk.md`](docs/module-sdk.md) |
| Data-only themes and locales | [`docs/asset-packages.md`](docs/asset-packages.md) |
| Game module checklist | [`docs/game-module.md`](docs/game-module.md) |
| Netplay | [`docs/netplay.md`](docs/netplay.md) |
| Sharing | [`docs/sharing.md`](docs/sharing.md) |
| Security | [`docs/security.md`](docs/security.md) |
| Release process | [`docs/releasing.md`](docs/releasing.md) |

## Contributing

Rook is in rapid architectural development. The most valuable contributions at this stage are
reproducible bug reports, compatibility testing, documentation fixes and reports of real-world
integration failures. Please discuss new game integrations, public API changes and substantial
architectural contributions before starting implementation. See [`CONTRIBUTING.md`](CONTRIBUTING.md)
for the exact policy and the gate.

## License

[MPL-2.0](LICENSE) for the platform, Apache-2.0 for the module contract package, and
GPL-3.0-only for `apps/desktop`. See [LICENSING.md](LICENSING.md) for the path-by-path scope.
