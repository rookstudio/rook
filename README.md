# ReLauncherEx — launcher

[![CI](https://github.com/ReLauncherMC/ReLauncherEx/actions/workflows/ci.yml/badge.svg)](https://github.com/ReLauncherMC/ReLauncherEx/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/net-10.0-512BD4.svg)](Directory.Build.props)

The **app** half: the extension-point broker, the CLI surface, the `rl` executable. The
**SDK** half — `Re.Abi`, the contract packages, the conformance host — is
[ReLauncherEx.Core](https://github.com/ReLauncherMC/ReLauncherEx.Core), the sibling repository
at `../launcher-core/`; it never references anything here.

| Project | Kind | Purpose |
|---|---|---|
| `src/Re.Host` | internal | Extension-point broker: plugin registration, resolve with policy+trust, idempotent `BuildAsync`/`ApplyAsync` reconciliation, component migrations, diagnostics, command registry and dispatcher. Invisible to plugins. |
| `src/Re.Cli.UiKit` | packable | The CLI visual language: composable Spectre primitives, the skin head, the shared `RendererRegistry.Default` a plugin registers its `TOut` renderers into, the property-table `Fallback`, Theme tokens. Clean of `Re.Host` and the contracts. |
| `src/Re.Cli` | packable | The surface: `ReCliApplication.Create(host, options)` builds a `Respect.CommandLine` application over a live host — declarations become descriptors, commands mount by declaration path, completion resolves through the host — plus `GameContextResolver` and the built-in `re.cli` plugin. |
| `src/Re.Cli.App` | exe (`rl`) | Composition root: host with app-local in-memory services (`Re.Cli.App.InMemory`), built-in and sample plugins, argv to the application. |
| `samples/Re.Sample.Mods` | packable | A reference third-party plugin: a mod-enable command with a completing argument, rendering through UiKit. References only contracts + UiKit, the shape hard-lint requires. |
| `tests/Re.Host.Tests` | tests | Behavioral broker tests, component migrations, a `PendingInvariants` inventory of deferred guarantees (each a skipped test with its reason). |
| `tests/Re.Cli.Tests` | tests | The surface end to end against the real `PluginHost`: routing and group synthesis, wire-name binding, the `--json` envelope, completion, UiKit renderers. |

Build: `dotnet build` (0 warning / 0 error — `TreatWarningsAsErrors`). Test: `dotnet test`.
The single authority on green is `./gate.sh`: it gates the SDK first, then holds the skip-count
baseline in both directions. Contributing: [CONTRIBUTING.md](CONTRIBUTING.md).

## Surface

```
rl game                     show the selected game context
rl game select <game-id>    persist a selection (refused unless a plugin contributed a GameDefinition)
rl plugin list              installed plugins, states and trust levels
rl mods enable <mod-id>     the sample plugin's command, with a completing argument
rl completion bash|zsh      the completion script for a shell (also fish, powershell)
```

Global options: `--help`, `--version`, `--json`, `--no-color`. Exit codes (POSIX): 0
success, 1 ran and failed, 2 command line not understood, 130 interrupted.

`--json` is the framework's envelope, not a per-command shape: the result is the `data`
member; a failure goes through `diagnostics`.

```json
{ "contractVersion": 1, "command": "plugin list", "commandId": "re.cli.plugin.list",
  "status": "Success", "exitCode": 0,
  "data": { "plugins": [ { "id": { "value": "re.cli" }, "state": "Active", "trust": "Trusted" } ] },
  "diagnostics": [] }
```

In machine mode the renderer is not called — no table can break the JSON. Usage errors
and diagnostics go to standard error.

## Respect.CommandLine

Parsing, routing, help, exit codes and completion come from `Respect.CommandLine`
([github.com/Hoxiee/Respect.CommandLine](https://github.com/Hoxiee/Respect.CommandLine)), a
framework of this project's own, consumed by project reference through the `RespectRoot`
property — a sibling checkout by default, overridable per machine (see
`Directory.Build.props`):
commands are data, and a `CommandDeclaration` may arrive from a plugin at any time.
Rendering stays in `Re.Cli.UiKit`.

`Re.Cli` is packable and reaches Respect through three `ProjectReference`s into that
repository; before publishing each must become a `PackageReference` with a matching entry
in `Directory.Packages.props` — cross-repository project references do not survive
packing.

## Deferred surface

`IPluginBuilder.AddCommand` registers commands into the host's registry;
`PluginHost.DispatchAsync` executes them — built-ins ride the same dispatcher as plugin
commands, and a test asserts it. Still ahead: third-party plugin loading at runtime
(manifests, signatures), the repo registry (`rl game list`/`install`), and group synthesis
for plugins installed after the catalog is built. See `docs/known-gaps.md` and
`docs/canon.md`.
