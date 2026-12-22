Status: pre-release · Owner: Rook maintainers · Read next: [docs/README.md](docs/README.md).

<div align="center">

<img src="src/Re.Cli.App/Brand/rl.svg" alt="Rook" width="88">

# Rook

**A modular platform for gaming ecosystems.**

A game-agnostic host, kernel and module SDK for .NET 10. Games, stores, account providers and other capabilities arrive as independent startup modules and data packs.

[![CI](https://github.com/rookstudio/rook/actions/workflows/ci.yml/badge.svg)](https://github.com/rookstudio/rook/actions/workflows/ci.yml)
[![License: MPL-2.0](https://img.shields.io/badge/license-MPL--2.0-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/net-10.0-512BD4.svg)](Directory.Build.props)
[![Status: pre-release](https://img.shields.io/badge/status-pre--release-orange.svg)](STATUS.md)

[Architecture](docs/architecture.md) · [Module SDK](docs/module-sdk.md) · [CLI](docs/cli.md) · [Install](docs/install.md) · [Support matrix](docs/support-matrix.md) · [Status](STATUS.md)

</div>

> **Pre-release:** there is no supported public release yet. Contracts and storage formats are still stabilizing, and breaking changes are expected. See [`STATUS.md`](STATUS.md) for what works today.

## Why Rook?

PC games come with separate launchers, mod managers, runtime installers and multiplayer tools, each with its own library, profiles and update model. Rook explores something different: one game-agnostic platform where each ecosystem keeps its own behavior.

- **Neutral core.** The base artifact contains no game name, command group or game-specific branch.
- **Modules, not branches.** Games, stores, account providers, sharing and multiplayer ship as startup modules and declarative data packs. The base archive ships `library`, `library.local` and `sharing`, plus Linux-only `proton`; accounts, providers and games are optional registry modules.
- **Reusable platform machinery.** Rook provides the host, kernel, module loading and trust, durable local state, product services, CLI and typed daemon transport.
- **Scriptable first.** `rl` is the primary interface, with text and `--json` output, shell completion, daemon operations and module authoring commands.

## Architecture

```mermaid
flowchart LR
    C["rook-core<br/>contracts and ABI"] --> H["Host<br/>module loader and product services"]
    C --> M["Modules<br/>games, accounts, stores, data packs"]
    M --> H
    H --> CLI["rl CLI and typed daemon"]
    H --> K["Kernel<br/>journal, capabilities, recovery, content store"]
    K --> S["Local state<br/>SQLite, XDG paths, credentials"]
```

A game becomes available by installing a module from a registry or a local package. [`rook-core`](https://github.com/rookstudio/rook-core) owns the contracts and ABI; this repository provides the host, kernel, product services, CLI and typed daemon transport. Read [`docs/architecture.md`](docs/architecture.md) and [`docs/module-sdk.md`](docs/module-sdk.md).

## What works today

- **One game library.** Installed games, Steam titles, imported launchers and local entries in one `rl library` read, with favorites, categories, tags, notes, custom art and a next action.
- **Mods and instances.** Native integrations own their loader and mod lifecycle; family packs cover closed BepInEx/Thunderstore and MelonLoader families as data.
- **Isolated profiles.** Named launch profiles, managed Wine/Proton prefixes, runners, DXVK/VKD3D components and per-profile environment or arguments.
- **Multiplayer.** `RLPARTY1` invites over an iroh tunnel, TCP and UDP, optional admission, reconnect and a signed community relay directory. Game joins stay per-game.
- **CLI and desktop.** `rl` is the primary, scriptable interface. The in-tree Avalonia desktop client (`apps/desktop/`) consumes the same typed daemon API and ships no business logic of its own; it runs from source while desktop packaging is still pending.
- **Local state.** XDG-aware files, SQLite product state and Linux Secret Service credentials. Nothing is uploaded by default.

## Install and run

There is no supported public release yet. Build and install the current checkout in one step:

```bash
./scripts/install-local.sh
rl --version
rl --help
```

`--with-modules` also installs every module package built in sibling `rook-games`/`rook-modules` checkouts. Modules install into the user module root and add their own command group:

```bash
rl status
rl module list
rl module registry list
rl module registry install minecraft
```

`rl --help` lists the commands; `--json` returns structured output; `--no-color` removes styling. The full surface is in [`docs/cli.md`](docs/cli.md), and packaging and install details are in [`docs/install.md`](docs/install.md).

### Desktop client

The Avalonia client is in `apps/desktop/Rook.Desktop.App` (thin shell over toolkit-neutral `Rook.Desktop.Core`). It is runnable from source but is **not packaged or distributed yet**. Start a daemon, then launch the shell:

```bash
rl daemon start
dotnet run --project apps/desktop/Rook.Desktop.App -c Release
```

The app accepts `--profile PATH` and `--root PATH` like the CLI. Use its Start/Restart/Retry controls if the daemon endpoint is unavailable or incompatible; closing the window performs an explicit ordered shutdown and never cancels running operations. Desktop packaging, tray integration, UI localization and asset-package theme/locale consumption remain future work.

New profiles open in Library; later launches restore the last route. **Add games** opens Discover with your search. Right-click a game or press **Shift+F10** for favorites, shortcuts and collections. You can also drag a game onto a sidebar destination. **Undo** reverses the last membership change. Filter by installation, source and status. Grid, posters, list, table, sorting and appearance settings are saved locally. If the registry is unavailable, Library still shows local game cards.

**Play** browses installed games independently of Library filters. Use Left/Right to select, Up/Down to change shelves, **Enter** to review a launch, **/** to search, and **Esc** to leave search or Couch mode. With SDL3 installed, use the D-pad or left stick, **LB/RB** for shelves, **A** to accept, **B** to go back, **X** for launch options, **Y** for game details, **Menu** for actions and **View** for fullscreen Couch mode. Confirm each required grant before applying a launch.

Use the tower to expand the compact sidebar. The game breadcrumb returns to its parent shelf. Open **More options** for Back, Forward, Overview, Operations and Doctor, or use **Alt+Left / Alt+Right** (**⌘+[ / ⌘+]** on macOS) for history. **/** or **Ctrl+F** (**⌘+F**) focuses search; **Esc** clears it. Connection details live in Doctor.

Preview the native client with the games and artwork from [the concept](design/Rook.html): `dotnet run --project apps/desktop/Rook.Desktop.Gallery -- --preview`. It uses temporary preferences, not your profile or daemon. Add `--only play`, `--only library-portrait`, `--only discover` or `--size 900x600 --themes light` to compare layouts. The preview cannot start a game.

Try the standalone controls with `dotnet run --project apps/desktop/Respect.Avalonia.UI.Gallery`. To use them in another Avalonia app, reference [Respect.Avalonia.UI](apps/desktop/Respect.Avalonia.UI/Respect.Avalonia.UI.csproj) and include `avares://Respect.Avalonia.UI/Theme.axaml` after `FluentTheme` as in the [gallery](apps/desktop/Respect.Avalonia.UI.Gallery/App.axaml).

Change [design tokens](design/tokens.json), run `./scripts/design-sync.sh`, then preview the client with `./scripts/design-shots.sh --no-fig`. Add `--only library-grid,library-empty --size 900x600 --scale 1.25` for compact snapshots. With OpenPencil installed, `./scripts/design-sync.sh --fig` updates Foundations and `./scripts/design-shots.sh` replaces Current. Filtered renders leave Current alone.

## Ecosystem

| Repository | What it owns |
| --- | --- |
| `rook` (this repo) | Host, kernel, CLI (`rl`), typed daemon and module host |
| [`rook-core`](https://github.com/rookstudio/rook-core) | Contracts, ABI, vocabulary and conformance tooling |
| [`rook-games`](https://github.com/rookstudio/rook-games) | Compiled game modules |
| [`rook-modules`](https://github.com/rookstudio/rook-modules) | Official providers such as accounts, Steam and netplay, plus family data packs |
| [`rook-registry`](https://github.com/rookstudio/rook-registry) | Signed discovery index and release scripts |
| [`rook-devkit`](https://github.com/rookstudio/rook-devkit) | Module-author workflow, templates and skills |
| [`ReLib`](https://github.com/rookstudio/ReLib) | .NET Minecraft metadata, install, launch, Java and auth libraries |

## Documentation

| I want to... | Go to |
| --- | --- |
| Build and run | [`docs/install.md`](docs/install.md) |
| Use the CLI | [`docs/cli.md`](docs/cli.md) |
| Understand the project | [`docs/vision.md`](docs/vision.md), [`docs/architecture.md`](docs/architecture.md) |
| See supported games | [`docs/support-matrix.md`](docs/support-matrix.md) |
| Extend with a module | [`docs/module-sdk.md`](docs/module-sdk.md), [rook-devkit](https://github.com/rookstudio/rook-devkit) |
| Review trust and security | [`docs/security.md`](docs/security.md) |
| Work on the code | [`CONTRIBUTING.md`](CONTRIBUTING.md), [`docs/README.md`](docs/README.md) |

## Support and status

The support matrix separates integration level from verification level and is the only canonical list: [`docs/support-matrix.md`](docs/support-matrix.md).

- Compiled game modules live in `rook-games`; family data packs and the catalog live in `rook-modules`.
- Minecraft is the only live-tested game. Other compiled modules are automated; generated family packs are unverified per game.
- Linux x86-64 CLI is the primary target. Windows is experimental and macOS is unverified.

## Security

Signatures, manifests and scoped services decide admission; they do not sandbox a module. `RL_MODULE_TRUST_MODE=permissive` is the default and still verifies any declared digest or signature; `pinned` requires both. Installing a module is installing an application with your user privileges. The boundary is [`docs/security.md`](docs/security.md).

## Build from source

Prerequisites: .NET 10 SDK, Rust, Python 3, `jq`, `bc`, `strings`, `tar`, `sha256sum`, `openssl`.

The build expects `rook-core` at `../rook-core` and ReLib at `../libs/ReLib`. Override `ReLibRoot` for another layout; Respect.CommandLine is restored from NuGet at the version pinned in `Directory.Packages.props`.

```bash
./gate.sh              # build, test, package and smoke-test rl
./workspace/verify.sh  # state, contract locks, docs check and friction
./workspace/train.sh   # every managed repository gate
```

The gate is the single authority on green. A green gate is engineering evidence, not production readiness. [`CONTRIBUTING.md`](CONTRIBUTING.md) explains the checks.

## Contributing

Contributions are welcome: bug reports, design feedback, documentation and new modules. Start with [`CONTRIBUTING.md`](CONTRIBUTING.md) and [`rook-devkit`](https://github.com/rookstudio/rook-devkit). If Rook looks like the right direction, star the repository to help others find it.

## License

[MPL-2.0](LICENSE) for the platform and Apache-2.0 for the module contract package. See [LICENSING.md](LICENSING.md).
