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

> **Pre-release:** no supported public release exists. Contracts and storage formats are stabilizing; breaking changes are expected. See [`STATUS.md`](STATUS.md).

## Why Rook?

PC games ship with separate launchers, mod managers, runtime installers and multiplayer tools, each
with its own library, profiles and update model. Rook explores one game-agnostic platform where each
ecosystem keeps its own behavior:

- **Neutral core.** The base artifact contains no game name, command group or game-specific branch.
- **Modules, not branches.** Games, stores, account providers, sharing and multiplayer ship as startup modules and declarative data packs. The base archive ships `library`, `library.local` and `sharing`, plus Linux-only `proton`; accounts, providers and games are optional registry modules.
- **Reusable machinery.** Host, kernel, module loading/trust, durable local state, product services, CLI and typed daemon transport.
- **Scriptable first.** `rl` is primary, with text/`--json` output, shell completion, daemon operations and module authoring commands.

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

A game becomes available by installing a module from a registry or local package.
[`rook-core`](https://github.com/rookstudio/rook-core) owns contracts and ABI; this repository
provides host, kernel, product services, CLI and typed daemon transport. See
[architecture](docs/architecture.md) and [module SDK](docs/module-sdk.md).

## What works today

- **One game library.** Installed games, Steam titles, imported launchers and local entries in one `rl library` read, with favorites, categories, tags, notes, custom art and a next action.
- **Mods and instances.** Native integrations own loader/mod lifecycle; family packs cover closed BepInEx/Thunderstore and MelonLoader families as data.
- **Isolated profiles.** Named launch profiles, managed Wine/Proton prefixes, runners, DXVK/VKD3D components, per-profile environment/arguments.
- **Multiplayer.** `RLPARTY1` invites over an iroh tunnel (TCP/UDP), optional admission, reconnect and a signed community relay directory. Game joins stay per-game.
- **CLI and desktop.** `rl` is primary and scriptable. The Avalonia client uses the same typed daemon API. [Linux Nightly](docs/install.md#rook-nightly) installs both for local testing.
- **Local state.** XDG-aware files, SQLite product state and Linux Secret Service credentials. Nothing is uploaded by default.

## Install and run

No supported public release yet. Build and install the current checkout, then inspect the installed
surface (`--with-modules` also installs packages built in sibling `rook-games`/`rook-modules`):

```bash
./scripts/install-local.sh
rl --version
rl --help
rl status
rl module list
rl module registry list
rl module registry install minecraft
```

`--json` returns structured output; `--no-color` removes styling. Full surface:
[`docs/cli.md`](docs/cli.md); install/packaging: [`docs/install.md`](docs/install.md).

### Desktop client

For a clean local Linux install run `./scripts/install-nightly.py`, then open **Rook Nightly** from the application menu. [Installation, profile and rollback](docs/install.md#rook-nightly). This is not a public release.

For development, `./workspace/dev.sh` builds all local modules and starts an isolated daemon with the desktop. Unchanged components are reused automatically. Use `--rebuild` after changing toolchains or dependency paths, `--no-build` to skip change detection, or `--check` to verify module loading without a window. For a regular daemon: `rl daemon start`, then `dotnet run --project apps/desktop/Rook.Desktop.App -c Release`. It accepts `--profile PATH`/`--root PATH`; Start/Restart/Retry handles an unavailable or incompatible endpoint. Closing the window does not cancel running operations.

New profiles open in Library; later launches restore the last route. **Add games** lets you choose a local executable, connect a store or search for games. **Manage modules → Catalog** searches all add-ons and installs or updates them. Right-click a game or **Shift+F10** opens favorites, shortcuts and collections: favorites/collections are shared with `rl library`; shortcuts, layouts, sorting and appearance stay local. Drag a game onto a sidebar destination; drag within or onto Pinned to pin or reorder—favorites and collections stay additive—and drag a pinned shortcut onto visible Library content or the Library nav link to unpin (other content does not unpin). **Esc** cancels a drag; **Undo** reverses the last membership or pin-order change; filter by installation, source and status. **Appearance** (palette button) sets theme (System/Light/Dark), accent, icon style (Line/Regular/Duotone) and icon animation, and opens **Customize layout…** to show/hide or reorder sidebar groups, app-bar tools and module links or reset layout; **More options** keeps **Customize layout…** when Appearance is hidden. Play and Library stay available, and the bundled library module supplies their shared catalog. Library layout buttons (grid, posters, list, table) sit beside local **View options** (compact spacing, captions below covers, highlight recent games) and **Sort games** by key (Recent, Name, Play time) with explicit Ascending/Descending. Sidebar buttons carry navigation indicators and module status (for example Sharing/Netplay badges and in-flight activity) instead of page bars. Without the registry, Library still shows local cards. Wide cards prefer scene art, posters cover art; a missing image falls back to the other format or a monogram. Clicking a menu button again dismisses its menu.

**Play** opens on installed games when available; **All games** includes games you can set up, independent of Library filters. Left/Right selects, Up/Down changes shelves, **Enter** plays, **/** searches, **Esc** leaves search/Couch mode. With SDL3, a green dot marks a connected gamepad (hover for its name); connecting a controller or entering Play shows hints, and mouse/keyboard hides them until the next controller input. D-pad/left stick move, **LB/RB** shelves, **A** accept, **B** back, **X** launch options, **Y** details, **Menu** actions, **View** fullscreen Couch. Library and Play share favorites, collections and aliases. Use **Library** and **Play** in the sidebar. On an empty shelf, **A** opens **Add games**. Change Desktop/Play in **More options**. Play works without a controller or Couch mode.

**Game details** opens on the game's preferred page. Selecting a profile for inspection does not activate it. **Add instance** groups creation, available pack catalogs and archive import. Dropping an archive on the shelf opens the same page. Choose a content category to filter installed items, inspect dependencies or edit a selection. In the catalog, open a title for details, **Install** one result or use **+** to collect several across searches and check them together.

**Settings → Action confirmations** defaults to **Standard**. Everyday actions run from the button you clicked. Rook still asks about decisions such as replacing data or giving a module full access. Choose **Detailed** for the exact permissions and manual approval, including **More actions → Review launch plan** and the **Advanced** launch preview.

**Activity** in the app bar (**Ctrl+J**, **⌘+J** on macOS) shows running tasks first. Open a task for details or cancel it explicitly. **View all operations** searches loaded history by game, instance, task or status. If the toolbar button is hidden, the shortcut opens history directly.

Use the tower to expand the compact sidebar; the game breadcrumb returns to its parent shelf. **More options** has Back, Forward, Overview, Operations and Doctor; **Alt+Left / Alt+Right** (**⌘+[ / ⌘+]** on macOS) navigate history. **/** or **Ctrl+F** (**⌘+F**) focuses search; **Esc** clears it. Connection details live in Doctor.

Preview concept artwork with `dotnet run --project apps/desktop/Rook.Desktop.Gallery -- --preview` (temporary preferences; `--only play|library-portrait|discover`, `--size 900x600 --themes light`; cannot start games). Try controls with `dotnet run --project apps/desktop/Respect.Avalonia.UI.Gallery`; in another Avalonia app reference [Respect.Avalonia.UI](apps/desktop/Respect.Avalonia.UI/Respect.Avalonia.UI.csproj) and include `avares://Respect.Avalonia.UI/Theme.axaml` after `FluentTheme` (see [gallery](apps/desktop/Respect.Avalonia.UI.Gallery/App.axaml)). Change [design tokens](design/tokens.json), run `./scripts/design-sync.sh`, then `./scripts/design-shots.sh --no-fig` (`--only library-grid,library-empty --size 900x600 --scale 1.25` for compact snapshots); with OpenPencil, `design-sync.sh --fig` updates Foundations and `design-shots.sh` replaces Current, while filtered renders leave Current alone.

## Ecosystem

| Repository | Owns |
|---|---|
| `rook` (this repo) | Host, kernel, CLI (`rl`), typed daemon and module host |
| [`rook-core`](https://github.com/rookstudio/rook-core) | Contracts, ABI, vocabulary and conformance tooling |
| [`rook-games`](https://github.com/rookstudio/rook-games) | Compiled game modules |
| [`rook-modules`](https://github.com/rookstudio/rook-modules) | Official providers (accounts, Steam, netplay) and family data packs |
| [`rook-registry`](https://github.com/rookstudio/rook-registry) | Signed discovery index and release scripts |
| [`rook-devkit`](https://github.com/rookstudio/rook-devkit) | Module-author workflow, templates and skills |
| [`ReLib`](https://github.com/rookstudio/ReLib) | .NET Minecraft metadata, install, launch, Java and auth libraries |

## Documentation

| I want to... | Go to |
|---|---|
| Build and run | [`docs/install.md`](docs/install.md) |
| Use the CLI | [`docs/cli.md`](docs/cli.md) |
| Understand the project | [`docs/vision.md`](docs/vision.md), [`docs/architecture.md`](docs/architecture.md) |
| See supported games | [`docs/support-matrix.md`](docs/support-matrix.md) |
| Extend with a module | [`docs/module-sdk.md`](docs/module-sdk.md), [rook-devkit](https://github.com/rookstudio/rook-devkit) |
| Review trust and security | [`docs/security.md`](docs/security.md) |
| Work on the code | [`CONTRIBUTING.md`](CONTRIBUTING.md), [`docs/README.md`](docs/README.md) |

## Support, security, build, license

- [`docs/support-matrix.md`](docs/support-matrix.md) separates integration from verification and is the only canonical list. Compiled games live in `rook-games`; family packs/catalog in `rook-modules`. Minecraft is the only live-tested game; other compiled modules are automated, generated family packs unverified per game. Linux x86-64 CLI is primary; Windows is experimental; macOS unverified.
- Signatures, manifests and scoped services decide admission; they do not sandbox a module. `RL_MODULE_TRUST_MODE=permissive` is default and still verifies any declared digest/signature; `pinned` requires both. Installing a module installs an application with your user privileges. Boundary: [`docs/security.md`](docs/security.md).
- Build prerequisites: .NET 10 SDK, Rust, Python 3, `jq`, `bc`, `strings`, `tar`, `sha256sum`, `openssl`; expects `rook-core` at `../rook-core` and ReLib at `../libs/ReLib` (override `ReLibRoot`); Respect.CommandLine restores from NuGet at the pinned version. Run `./gate.sh` (build/test/package/smoke), `./workspace/verify.sh` (state, contract locks, docs check, friction) or `./workspace/train.sh` (every managed gate). The gate is the single authority on green and engineering evidence, not production readiness; [`CONTRIBUTING.md`](CONTRIBUTING.md) explains checks.
- Contributions welcome: bug reports, design feedback, documentation and new modules. Start with [`CONTRIBUTING.md`](CONTRIBUTING.md) and [`rook-devkit`](https://github.com/rookstudio/rook-devkit). License: [MPL-2.0](LICENSE) for the platform and Apache-2.0 for the module contract package; see [LICENSING.md](LICENSING.md).
