# Rook

[![CI](https://github.com/rookstudio/rook/actions/workflows/ci.yml/badge.svg)](https://github.com/rookstudio/rook/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/net-10.0-512BD4.svg)](Directory.Build.props)

The **app** half: the extension-point broker, durable product services, the CLI surface, and the
`rl` executable. The base artifact contains no game module. Official games live in
[rook-games](https://github.com/rookstudio/rook-games), one directory per game, and ship as separate
startup modules. The **SDK** half — `Re.Abi`, contract packages, and the conformance host — is
[Rook Core](https://github.com/rookstudio/rook-core), the sibling repository at
`../rook-core/`; it never references anything here.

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

Build with `dotnet build`; warnings are errors. Test with `dotnet test`. The single authority on
green is `./gate.sh`: it gates Rook Core first, builds and tests the launcher, enforces the
zero-skip and English-only baselines and the per-assembly test baseline in
`tests/test-baseline.txt`, publishes the release executable, and smoke-tests it without a system
.NET runtime. The gate computes the current test totals from the runner output; a result from an
earlier source state is not a substitute for checking the current one.

`Re.Cli` and `Re.Cli.UiKit` are consumed by project reference inside this tree: `Re.Cli` references
the sibling `Respect.CommandLine` checkout and `Re.Product`, which is not packable. They do not
ship as standalone packages; publish them only after replacing those project references with
matching `PackageReference` entries. The known exception is `Re.Module.Minecraft`, which
references `Re.Cli.UiKit` directly; the 8b lock covers the samples and plugin-facing contracts, not
that shipped game module.

## Using the terminal launcher

Run `rl` to see the launcher version, the number of loaded modules, and shortcuts to each
available game's status or menu. On a colour terminal the [Rook mark](src/Re.Cli.App/Brand/rl.svg)
sits beside the library; it shrinks or drops out before it would break a command. The mark is
embedded in `rl`, so it needs neither an icon font nor a file beside the executable. With an
empty library the page points to the package install command when available. `rl status` puts
games needing attention first, with setup progress and the next action
for each. `rl --help` opens the command directory. In a group such as `rl module --help`,
**Commands** shows full invocations with their required input; **Explore** links directly to
nested menus. A leaf such as `rl module install --help` puts the invocation and examples before
the option reference. Module-contributed commands use these same pages. Entering a bare group
shows the menu on stderr and returns exit code 2.

The route at the top identifies each result in scrollback. `rl overview` keeps installation,
selection and the next action together for each game. `rl module list` shows the inventory
first, then trust settings and manifest details. Prompts stay inline; a live operation fits its
stage and percentage on one line, and redirected progress prints only its final status.
Lists switch to labelled records when their columns would crowd a narrow terminal. Use
`--no-color` for unstyled text without artwork and `--json` for the structured result. These
are ordinary scrolling commands: no alternate screen, pager, or icon font is required.
`rl kernel snapshot SUBJECT --kind KIND` reports what a snapshot would cover for any ecosystem that
claims the snapshotable verb. The former top-level snapshot route no longer exists; use the
`kernel` group.
Exit codes are part of the interface: `0` means the requested state is in place (including an
already-stopped daemon and an empty operation list), `1` means the operation failed or was refused,
and `2` means the command line was misused.

## Prerequisites

Building and gating need the .NET 10 SDK, the Rust toolchain (`cargo`), `protoc`, `jq`, `bc`,
`strings` (binutils), `tar`, `sha256sum` and network access once for the SDK package consumer
check. The desktop package check additionally needs Flutter and an X11/Wayland session; `gate.sh`
skips that step and says so when `flutter` is not installed. Live game checks add Java and a
display.

## Release artifact

```bash
./gate.sh
```

The distributable is `artifacts/rl-linux-x64.tar.gz`. It contains a self-contained, single-file
Linux x86-64 `rl` executable plus the platform modules `accounts` and `sharing` under `modules/`.
It requires no system .NET runtime and contains no game. Optional sign-in providers and games are
separate startup packages published through the official registry.

```bash
scripts/install.sh artifacts/rl-linux-x64.tar.gz
rl status
```

`gate.sh` writes `artifacts/rl-linux-x64.tar.gz.sha256` beside the archive. The installer verifies a
sibling checksum when present and fails closed on a mismatch; `--sha256 HEX` pins a digest and
`--no-verify` is the explicit opt-out. The CLI is installed under
`${XDG_DATA_HOME:-$HOME/.local/share}/relauncher/cli` and linked as `~/.local/bin/rl`; the desktop
bundle keeps its separate `relauncher/app` root.

The user module root is `$XDG_DATA_HOME/relauncher/user-modules` by default; replacing the launcher
bundle on upgrade leaves it untouched. Packages from a registry can be installed with:

```bash
rl module list
rl module registry list
rl module registry install minecraft
rl status
```

The default index is served as a static file from
`https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json`, with a jsDelivr
mirror when that host fails. Neither endpoint uses the GitHub REST API, so discovery consumes no
API quota. Pass `--registry <index.json|URL>` or set `RL_REGISTRY` for a local or community source.

The official index, child registries and module manifests are signed with an ECDSA P-256 key. Its
public half is embedded in `rl` (SHA-256
`f2c4b8bea365d725fddfa185b2466dc55281ebb6a34c23ceefbcb6b819f30f4e`), so default permissive trust
verifies the official release and `RL_MODULE_TRUST_MODE=pinned` accepts it without an extra key
file. `RL_REGISTRY_TRUST_KEY` and `RL_MODULE_TRUST_KEY` replace the anchor for a deployment that
signs its own release. See [`docs/known-gaps.md`](docs/known-gaps.md).

## Desktop

The desktop shell and its daemon start together with one command:

```bash
scripts/desktop.sh
```

It builds the release daemon and Flutter bundle on first use, starts `relaunchd` on loopback, opens
the window and stops the daemon it started when the window closes. If a daemon is already listening,
the script attaches to it instead. Flutter is required for this path; without it the desktop package
step is skipped by the gate and `scripts/desktop.sh` cannot build the shell.

The daemon writes a per-run token to the first of `RELAUNCHD_TOKEN_FILE`,
`$XDG_RUNTIME_DIR/relauncher/daemon.token`, `$XDG_STATE_HOME/relauncher/daemon.token` or
`$HOME/.local/state/relauncher/daemon.token` (mode `0600`, directory `0700`), with `relaunchd.pid`
beside it. Every RPC must carry it in the `x-relauncher-token` metadata header; the desktop client
reads the same search order and reports `DAEMON_TOKEN_MISSING` if it cannot find the file. To produce a self-contained Linux x64 directory and archive that
carries its own `rl` core, modules, daemon and Flutter bundle:

```bash
scripts/package-desktop.sh
```

The result is `artifacts/relauncher-desktop-linux-x64/` and its `.tar.gz`; run its `run.sh` to start.

## Games

Games are discovered as startup modules. A game package declares its own commands, product plugins,
readiness probes and share adapter; the base binary contains no game command group or launch
branch. Install a game package and its commands appear under `rl <id>` dynamically:

```bash
rl module install /path/to/<game>-1.0.0.tar.gz
rl status
rl <game> play
```

Official game packages are built from [rook-games](https://github.com/rookstudio/rook-games).
Signature and digest verification is implemented; the official release is signed with the embedded
key, while `RL_MODULE_TRUST_MODE=pinned` refuses third-party packages that are not signed by the
configured anchor. The official registry is published from a generated static branch; `rl module
registry install <game>` works without an explicit source. The official
optional account providers — Microsoft and Ely.by — live in
[rook-modules](https://github.com/rookstudio/rook-modules); neither is required by this
repository. Community publishers can offer their own registries separately. See `docs/module-sdk.md`
for the external module contract, package verification and conformance check, and
`../rook-games/games/<id>/README.md` for the integration seams of each shipped game.
