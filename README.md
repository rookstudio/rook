# Rook

[![CI](https://github.com/rookstudio/rook/actions/workflows/ci.yml/badge.svg)](https://github.com/rookstudio/rook/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/net-10.0-512BD4.svg)](Directory.Build.props)

The **app** half: the extension-point broker, durable product services, the CLI surface and the `rl`
executable. The base artifact contains no game module; official games live in
[rook-games](https://github.com/rookstudio/rook-games) as separate startup modules. The **SDK** half
is [Rook Core](https://github.com/rookstudio/rook-core) at `../rook-core/`, which never references
this repository.

| Project | Kind | Purpose |
|---|---|---|
| `src/Re.Host` | internal, bundled in SDK | Extension-point broker: plugin registration, policy and trust, component migrations, diagnostics, command registry, and dispatcher. Product plugins do not reference it; trusted module authors get host workflows through the SDK package. |
| `src/Re.Cli.UiKit` | library (not a standalone package) | Composable Spectre primitives, bounded raster previews, renderers, fallback presentation, and theme tokens. |
| `src/Re.Cli` | library (not a standalone package) | Dynamic `Respect.CommandLine` surface over a live host, including platform and diagnostic command declarations; game declarations arrive from modules. |
| `src/Re.Cli.App` | exe (`rl`) | Platform-only composition root. Wires durable state, jobs, credentials, workflows, the daemon and module discovery; it references no game. |
| `src/Re.Modules` | internal | Host-side module loader, manifest trust verification, local deployment, registry client and the `rl module *` management surface; the module contract itself lives in `Re.Module.Contracts`. |
| `src/Re.Module.Sdk` | packable | Full module package for games: contracts, compatibility shim and the host, kernel, local-path and terminal UI implementations. |
| `src/Re.Module.Contracts` | packable | Module contract assembly and thin package: entry contract, conformance, product/account/share seams, progress and daemon submit contracts; no host or native dependencies. |
| `src/Re.Module.Testing` | test host (project reference only) | Real `PluginHost` and `ReCliApplication` dispatcher over an in-memory platform, for a module's own acceptance suite. Not a second launcher and not a sandbox. |
| `src/Re.Product` | internal, bundled in SDK | Surface-neutral product command contracts, presentation helpers and daemon-submit helpers shared by modules. |
| `src/Re.Sharing` | internal | Game-neutral shared profiles: portable codes, revisions, attachment custody, durable follows, feeds and synchronisation. |
| `src/Re.Application` | internal, bundled in SDK | Product workflows for reconciliation, supervised launch, background operations, progress models, and diagnostics. |
| `src/Re.Platform.Local` | internal, bundled in SDK | XDG-aware SQLite state, local jobs, and Linux Secret Service credentials. |
| `src/Re.Kernel` | internal, bundled in SDK | Neutral effect execution: journal, capabilities, realms, content store, recovery, bounded fetch, archive projection, and process supervision. |
| `src/Re.Steam` | internal | Game-neutral Steam discovery: libraries, app manifests, Workshop content and client commands. |
| `src/Re.Accounts` | internal | Provider-neutral account records, capabilities, credential bundles, selectors and session broker. |
| `modules/Re.Module.Accounts` | module | Offline identity, durable account storage, per-consumer selection and the global `rl account` surface. |
| `modules/Re.Module.Sharing` | module | The global `rl share` surface: shared game profiles, codes, feeds and synchronisation. |

Build with `dotnet build`; warnings are errors. Test with `dotnet test`. `./gate.sh` is the single
authority on green: it gates Rook Core, builds and tests the launcher, enforces the skip, English-only
and per-assembly baselines, publishes the release executable and smoke-tests it without a system
.NET runtime. It is also the release build; the **Release artifact** section describes its output.

`Re.Cli` and `Re.Cli.UiKit` are consumed by project reference inside this tree (`Re.Cli` references
the sibling `Respect.CommandLine` checkout and the non-packable `Re.Product`), so publish them only
after replacing those with `PackageReference` entries. The known exception is `Re.Module.Minecraft`,
which references `Re.Cli.UiKit` directly; the 8b lock covers samples and plugin-facing contracts,
not that shipped game module.

## Using the terminal launcher

Run `rl` to see the version, loaded-module count and a shortcut to each available game's status or
menu. On a colour terminal the [Rook mark](src/Re.Cli.App/Brand/rl.svg) sits beside the library
(embedded in `rl`, no icon font or side file) and shrinks or drops out before it would break a
command. With an empty library the page points to the package install command when available.
`rl status` puts games needing attention first, with setup progress and the next action for each.
`rl stats summary` reads the local play-time ledger: total, today/week/month, every game's time,
session count and live sessions. `rl stats game <id>`, `rl stats sessions`, `rl stats current`,
`rl stats export --out FILE` and `rl stats clear --yes` are the rest of the surface. The launcher
records the session at the launch boundary, so a game module does not keep its own counter; the
daemon also closes sessions whose process or launching child disappeared. Nothing is uploaded.
`rl --help` opens the command directory; in a group such as `rl module --help`, **Commands** shows
full invocations and **Explore** links to nested menus, while a leaf such as `rl module install
--help` puts the invocation and examples first. A bare group shows its menu on stderr and exits 2.

The route at the top identifies each result in scrollback. `rl overview` keeps installation,
selection and the next action together; `rl module list` shows the inventory first, then trust
settings and manifest details. Prompts stay inline, a live operation fits its stage and percentage
on one line, and redirected progress prints only its final status. Lists switch to labelled records
when columns would crowd a narrow terminal. Use `--no-color` for unstyled text without artwork and
`--json` for the structured result; no alternate screen, pager or icon font is required.
`rl kernel snapshot SUBJECT --kind KIND` reports what a snapshot would cover for any ecosystem that
claims the snapshotable verb. `rl --version` prints the launcher version, the module contract
version (`2`) and the bundled contracts assembly version. Exit codes: `0` means the requested state
is in place (including an already-stopped daemon and an empty operation list), `1` means failure or
refusal, `2` means the command line was misused.

## Prerequisites

Building and gating need the .NET 10 SDK, the Rust toolchain (`cargo`), `protoc`, `jq`, `bc`, `strings`
(binutils), `tar`, `sha256sum` and one-time network for the SDK consumer check. The desktop package
check needs Flutter and an X11/Wayland session (skipped when absent); live game checks add Java and a display.

## Release artifact

The distributable is `artifacts/rl-linux-x64.tar.gz`: a self-contained Linux x86-64 `rl` plus the
platform modules `accounts` and `sharing` under `modules/`. It needs no system .NET runtime and
contains no game; optional sign-in providers and games are separate startup packages.

```bash
scripts/install.sh artifacts/rl-linux-x64.tar.gz
rl status
```

`gate.sh` writes `artifacts/rl-linux-x64.tar.gz.sha256` beside the archive; the installer verifies a
sibling checksum when present and fails closed on mismatch (`--sha256 HEX` pins a digest,
`--no-verify` opts out). The CLI installs under `${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli`
and links as `~/.local/bin/rl`; the desktop bundle keeps its separate `rook/app` root.

A release tag (`vX.Y.Z`) runs the signed release workflow, which publishes the CLI, desktop bundle,
checksums and `update.json`; `rl update check` reads the stable source by default. The separate
`sdk-vX.Y.Z` tag publishes `Re.Module.Contracts` and `Re.Module.Sdk`; the exact commands, required
secrets and clean-install checks are in [`docs/releasing.md`](docs/releasing.md). The end-to-end
delivery contract for launcher updates, module dependency transactions, revocation and daemon
version skew is [`docs/delivery.md`](docs/delivery.md).

The user module root is `$XDG_DATA_HOME/rook/user-modules` by default; replacing the launcher
bundle on upgrade leaves it untouched. Packages from a registry can be installed with:

```bash
rl module list
rl module registry list
rl module registry install minecraft
rl status
```

The default index is a static file from
`https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json`, with a jsDelivr
mirror and no GitHub REST API use; pass `--registry <index.json|URL>` or set `RL_REGISTRY` for a
local or community source. Four separate ECDSA P-256 keys are embedded: updates and release sums
(SHA-256 `15ead9c7e70e0d669199c78d3ef378b49cb7deb44971bfb780d889924e0443a5`), registry indexes and
child registries (`f65aea61b6f1f772811a6b1766f0f3ec73e01d98f9007e5d9cd6e03dfb5a074f`), module
manifests (`6d5a2a4fbd0c2f906949a73f08bf959bc15a1f64de37a50506132a61b389fe38`) and revocations
(`510f1198f126f43580e2077a1b09242e563329baaf84c099c941a1961df83407`). Replace any anchor
independently with `RL_UPDATE_TRUST_KEY`, `RL_REGISTRY_TRUST_KEY`,
`RL_MODULE_TRUST_KEY`/`RL_MODULE_TRUST_KEYS` and `RL_REVOCATION_TRUST_KEY`. See
[`docs/known-gaps.md`](docs/known-gaps.md).

## Desktop

The desktop shell and its daemon start together with one command:

```bash
scripts/desktop.sh
```

It builds the release daemon and Flutter bundle on first use, starts `rookd` on loopback, opens
the window and stops the daemon it started when the window closes; an already-listening daemon is
attached to instead. Without Flutter the gate skips the desktop package and this script cannot
build the shell.

The daemon writes a per-run token to the first of `ROOKD_TOKEN_FILE`,
`$XDG_RUNTIME_DIR/rook/daemon.token`, `$XDG_STATE_HOME/rook/daemon.token` or
`$HOME/.local/state/rook/daemon.token` (mode `0600`, directory `0700`), with `rookd.pid`
beside it. Every RPC carries it in the `x-rook-token` header; the client reads the same order
and reports `DAEMON_TOKEN_MISSING` when none is readable. To package a self-contained Linux x64
directory with its own `rl`, modules, daemon and Flutter bundle:

```bash
scripts/package-desktop.sh
```

The result is `artifacts/rook-desktop-linux-x64/` and its `.tar.gz`; run its `run.sh` to start.
After the one-time install, the same signed manifest updates the desktop bundle separately:

```bash
rl update desktop check
rl update desktop apply
rl update desktop rollback
```

Settings can check and stage the signed desktop bundle; the packaged `run.sh` swaps it on the next
launch. The commands remain available for scripted and headless updates.

## Games

Games are startup modules: a package declares its commands, product plugins, one game status and
its share adapter, and the base binary contains no game command group or launch branch. Every
packaged game module on this line is built against module contract 2 and declares
`"minHostApi": 2`; an assembly built against contract 1 is refused before load and must be
rebuilt. Install a game and its commands appear under `rl <id>`:

```bash
rl module install /path/to/<game>-1.0.0.tar.gz
rl status
rl <game> play
```

Official game packages are built from [rook-games](https://github.com/rookstudio/rook-games) and
signed with the embedded key; `RL_MODULE_TRUST_MODE=pinned` refuses third-party packages not signed
by the configured anchor, and `rl module registry install <game>` needs no explicit source. The
optional Microsoft and Ely.by providers live in
[rook-modules](https://github.com/rookstudio/rook-modules); publishers may run their own
registries. See `docs/module-sdk.md` for the module contract, verification and conformance check,
and `../rook-games/games/<id>/README.md` for each game's integration seams.
