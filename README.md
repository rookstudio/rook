# ReLauncherEx — launcher

The **app** half of the platform: the extension-point broker, the command-line surface, and the
`rl` executable. What a user downloads. The **SDK** half — `Re.Abi`, the contract packages and the
conformance host — lives in the sibling repository `../launcher-core/`, which a plugin author
references and which never references anything here.

| Project | Kind | Purpose |
|---|---|---|
| `src/Re.Host` | internal | Extension-point broker: plugin registration, resolve with policy+trust, idempotent `BuildAsync`/`ApplyAsync` reconciliation, component migrations, diagnostics, the command registry and dispatcher. Never referenced by plugins. |
| `src/Re.Cli.UiKit` | packable | The unified CLI visual language: composable Spectre primitives, the skin head, the shared `RendererRegistry.Default` a plugin registers its `TOut` renderers into, the property-table `Fallback`, and the Theme tokens. Clean of `Re.Host` and of the contract packages, so a plugin may reference it. |
| `src/Re.Cli` | packable | The surface: `ReCliApplication.Create(host, options)` builds a `Respect.CommandLine` application over a live host — declarations become descriptors, commands mount by their declaration path, completion resolves through the host — plus `GameContextResolver` and the built-in `re.cli` plugin (`game`, `game select`, `plugin list`). |
| `src/Re.Cli.App` | exe (`rl`) | Composition root: constructs the host with app-local in-memory services (`Re.Cli.App.InMemory`), registers the built-in and sample plugins, hands argv to the application. |
| `samples/Re.Sample.Mods` | packable | A reference third-party plugin: a mod-enable command whose argument completes against a plugin-owned catalog and whose result renders through UiKit. References only contracts + UiKit — the shape hard-lint requires of a real plugin. |
| `tests/Re.Host.Tests` | tests | Behavioral broker tests, component migrations, and a `PendingInvariants` inventory of deferred guarantees (each a skipped test carrying its reason). |
| `tests/Re.Cli.Tests` | tests | The surface end to end against the real `PluginHost`: routing and group synthesis, binding from wire names, the `--json` envelope, completion driven the way a shell drives it, and the UiKit renderers. |

Build: `dotnet build` (0 warning / 0 error — `TreatWarningsAsErrors`). Test: `dotnet test`.

## Surface

```
rl game                     show the selected game context
rl game select <game-id>    persist a selection (refused unless a plugin contributed a GameDefinition)
rl plugin list              installed plugins, states and trust levels
rl mods enable <mod-id>     the sample plugin's command, with a completing argument
rl completion bash|zsh      the completion script for a shell (also fish, powershell)
```

Global options come from the framework: `--help`, `--version`, `--json`, `--no-color`. Exit codes are
POSIX — 0 success, 1 the command ran and failed, 2 the command line was not understood and nothing
ran, 130 interrupted.

`--json` is the framework's envelope, not a per-command shape: the command's own result is the
`data` member, and a failure is reported through `diagnostics` rather than in place of the payload.

```json
{ "contractVersion": 1, "command": "plugin list", "commandId": "re.cli.plugin.list",
  "status": "Success", "exitCode": 0,
  "data": { "plugins": [ { "id": { "value": "re.cli" }, "state": "Active", "trust": "Trusted" } ] },
  "diagnostics": [] }
```

Nothing else reaches standard output in machine mode: the renderer is not called at all, so no
table can break the JSON. Usage errors and diagnostics go to standard error.

## Respect.CommandLine

Parsing, routing, help, exit codes and completion come from `Respect.CommandLine`
(`../../Respect.CommandLine`, v0.1.0-preview.1) — a framework of this project's own, because
`Spectre.Console.Cli` cannot register a command while the process is running, and "commands as
data" means a `CommandDeclaration` may arrive from a plugin at any time. Rendering stays in
`Re.Cli.UiKit`.

`Re.Cli` is packable and reaches Respect through three `ProjectReference`s into that repository.
**Before publishing**, each must become a `PackageReference` with a matching entry in
`Directory.Packages.props`: a project reference across repositories does not survive packing.

## Deferred surface

`IPluginBuilder.AddCommand` registers commands into the host's registry and `PluginHost.DispatchAsync`
executes them — built-in commands ride the same dispatcher as plugin commands, and a test asserts it.
Still ahead: loading third-party plugins at runtime (manifests, signatures) instead of the composition
root's two static registrations, and the repo registry (`rl game list`/`install`). Group synthesis is
early for the same reason, so a plugin installed after the catalog is built brings children whose
parent group does not yet exist — recorded, with the rest of what is deliberately left open, in
`docs/known-gaps.md`. The invariants and the success signs they answer to are in `docs/canon.md`.
