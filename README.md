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
| `src/Re.Cli.UiKit` | packable | Composable Spectre primitives, bounded raster previews, renderers, fallback presentation, and theme tokens. |
| `src/Re.Cli` | packable | Dynamic `Respect.CommandLine` surface over a live host, including platform and diagnostic command declarations; game declarations arrive from modules. |
| `src/Re.Cli.App` | exe (`rl`) | Platform-only composition root. Wires durable state, jobs, credentials, workflows, the daemon and module discovery; it references no game. |
| `src/Re.Modules` | internal | Host-side module loader, manifest trust verification and local deployment; the module contract itself lives in `Re.Module.Sdk`. |
| `src/Re.Module.Sdk` | packable | One-reference external module contract, conformance check and manifest stamp. |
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
zero-skip and English-only baselines, publishes the release executable, and smoke-tests it without
a system .NET runtime. The gate computes the current test totals from the runner output; a result
from an earlier source state is not a substitute for checking the current one.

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
the script attaches to it instead. To produce a self-contained Linux x64 directory and archive that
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
