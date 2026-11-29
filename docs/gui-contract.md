# GUI contract

This document is the seam a GUI builds on. The Flutter shell in `apps/desktop` and the Rust gRPC
adapter in `daemon` drive the real `rl` core end to end; this is still an early product surface, not a
stable release. The contract fixes the machine surface so a graphical client does not have to parse
terminal text or reimplement product rules.

## Read the same commands as the terminal

Every product command supports `--json`. The command result is wrapped in the CLI envelope, and the
typed payload lives at `data.payload`:

```json
{
  "data": {
    "succeeded": true,
    "schemaVersion": 1,
    "fields": [
      { "label": "Instances", "value": "main" }
    ],
    "payload": {
      "instances": [
        {
          "id": "main",
          "name": "Main",
          "gameId": "eco:minecraft",
          "gameVersion": "1.21.1",
          "loader": null,
          "selected": true,
          "installed": true,
          "pendingInstall": false,
          "accountId": null,
          "java": { "mode": "Automatic", "target": null, "requiredMajor": null },
          "launch": {
            "minimumMemoryMiB": 512,
            "maximumMemoryMiB": 4096,
            "window": { "width": 854, "height": 480, "fullscreen": false },
            "server": { "address": null, "port": null },
            "extraJvmArguments": [],
            "environmentVariables": {},
            "preLaunchCommand": null,
            "postExitCommand": null
          }
        }
      ],
      "selectedInstanceId": "main"
    }
  }
}
```

`fields` remain the plain-text truth and the compatibility surface for existing scripts. `payload`
is omitted when a command has no typed shape yet. `schemaVersion` is
`Re.Product.LauncherContract.Version`; bump it only for an incompatible payload change.

### Command catalog

`rl commands` is a platform command, not a game command. It returns every
declaration the host loaded:

```json
{
  "data": {
    "payload": {
      "commands": [
        {
          "id": "re.product/minecraft.instance.create",
          "path": ["minecraft", "instance", "create"],
          "summary": "Create a named Minecraft instance",
          "description": null,
          "examples": ["rl minecraft instance create ..."],
          "execution": "standard",
          "preflight": null,
          "params": [
            {
              "name": "name",
              "kind": "Argument",
              "wireType": "String",
              "required": true,
              "position": 0,
              "longName": null,
              "shortName": null,
              "help": "A name for the new instance.",
              "enumValues": [],
              "effect": null
            }
          ]
        }
      ]
    }
  }
}
```

A game module contributes this metadata through its normal command declarations.
`execution` is routing metadata: `standard`, `read-only`, `long-running` or
`external-handoff`. A parameter's optional `effect` is `network`, `process`, `write` or `delete`,
so a generated form can show consent before it submits. Optional `preflight` names a read-only
command that explains the plan; a form runs it with the same named/positional values and will not
submit a consent-bearing command until the preview succeeds. None of these fields is authorization:
the command still refuses without its flags.

The GUI derives its paths and forms from it; it never names a game command. The Modules page uses
the same catalog for `module install`, `verify`, `update` and `remove`, and runs `module audit` as a
plain read-only command. A module package argument declares `File`, so the generated form offers a
browse control; the backend accepts either that archive or a directory. After a successful change
the page refreshes the overview and the command catalog, because a separately installed game adds
a new workspace and command root. The Discover page renders `module registry list`; its install
control runs `module registry install <id>` and refreshes the same overview/catalog.

### Payload-bearing commands

| Command | `data.payload` type | Use |
|---|---|---|
| `rl overview` | `LauncherOverview` | Home screen in one read: accounts plus every game's readiness and instances |
| `rl status` | `LauncherGameList` | Readiness-only game list (kept for the terminal first run) |
| `rl account login` / `show` / `refresh` | `LauncherAccountView` | Account picker/detail |
| `rl account list` | `LauncherAccountList` | Account picker |
| `rl account use` | `LauncherAccountSelection` | Confirmation of a consumer binding |
| `rl minecraft instance list` | `LauncherInstanceList` | Instance list |
| `rl minecraft instance show/create/use/rename/configure` | `LauncherInstanceView` | Instance detail and form result |
| `rl minecraft instance plan` | `LauncherInstallPlanView` | Consent dialog: sources, bytes, stages |
| `rl minecraft instance install/repair` | `LauncherInstallResult` | Install/repair outcome |
| `rl minecraft instance launch` | `LauncherLaunchResult` | Launch outcome |
| `rl minecraft play` | `LauncherPlayView` | Guided flow: account, instance, install stage, launch stage |
| `rl minecraft version list` | `LauncherVersionList` / `LauncherLoaderVersionList` | Version and loader pickers |
| `rl minecraft version show` | `LauncherVersionView` / `LauncherLoaderVersionView` | Details |
| `rl minecraft status` | `Re.Cli.App.StatusView` | Minecraft-specific overview (already typed before the envelope change) |
| `rl minecraft java list` | `LauncherJavaRuntimeList` | Java settings: one runtime row per instance |
| `rl minecraft java select` / `java doctor` | `LauncherJavaRuntimeView` | Resolved runtime detail |
| `rl minecraft java install` | `LauncherJavaInstallView` | Managed runtime install outcome |
| `rl minecraft pack inspect` | `LauncherPackView` | Pack preview before import |
| `rl minecraft pack import` | `LauncherPackImportView` | Import outcome with steps applied |
| `rl minecraft pack export` | `LauncherPackExportView` | Export target and generation |
| `rl minecraft snapshot create` | `LauncherSnapshotView` | New restore point |
| `rl minecraft snapshot list` | `LauncherSnapshotList` | Restore point picker |
| `rl minecraft snapshot restore` | `LauncherSnapshotRestoreView` | Restore outcome with its safety snapshot |
| `rl minecraft snapshot delete` | `LauncherSnapshotDeleteView` | Deletion confirmation |
| `rl minecraft store collect` | `LauncherStoreCollectionView` | Dry run or sweep in one shape, numbers not phrasing |
| `rl sunrise status` | `SunriseStatusView` | Sunrise home: build, prepared state, session, instances |
| `rl sunrise instances` | `SunriseInstanceList` | Sunrise instance list |
| `rl sunrise show` | `SunriseInstanceView` | Sunrise instance detail |
| `rl sunrise versions` | `SunriseVersionList` | Sunrise release picker |
| `rl sunrise accounts` | `SunriseAccountView` | Whether Play can use an online session |
| `rl sunrise mods` | `SunriseModList` | Installed Sunrise mod files |
| `rl sunrise install` / `prepare` / `setup` | `SunriseResultView` | Setup outcome and next command |
| `rl ops list` | `LauncherOperationListView` | Operations the daemon hosts |
| `rl doctor` | `LauncherDoctorView` | Health verdict and every probe finding |
| `rl module list` | `ModuleListView` | Installed modules with kind and origin (`bundled`/`user`), the writable root and bundled roots, verified trust evidence, permissions, declared capabilities, diagnostics and the trusted-code warning |
| `rl module audit` | `ModuleAuditView` | Non-executing manifest trust audit across bundled and user roots, with module origin and the trusted-code warning |
| `rl module registry list` / `verify` | `ModuleRegistryView` | Signed registry offers, display metadata, optional/default flags, dependencies, installed state and the trusted-code warning |
| `rl module registry install` | `ModuleRegistryInstallView` | Packages written by a registry install, with source, freshness and skipped/bundled notes in the flat fields |
| `rl module new` | `ModuleNewView` | Generated module root, project, tests, entry and group |
| `rl share list` | `LauncherShareProfileList` | Every owned and followed shared profile |
| `rl share targets` | `LauncherShareTargetList` | Local targets the installed games can export |
| `rl share create` / `show` / `refresh` | `LauncherShareProfileView` | Captured or refreshed profile detail |
| `rl share code` | `LauncherShareCodeView` | One-line code for clipboard or file output |
| `rl share preview` | `LauncherSharePreviewView` | Consent dialog: steps, sources, bytes, conflicts |
| `rl share import` | `LauncherShareImportView` | Materialized profile and local target |
| `rl share update` | `LauncherShareCheckView` | One profile's feed state or applied update |
| `rl share sync` | `LauncherShareSyncView` | Per-profile results of a tracked run |
| `rl share publish` | `LauncherSharePublishView` | Published file and feed path |

The payload records live in `src/Re.Product/LauncherContract.cs` and
`src/Re.Product/LauncherSurfacePayloads.cs`; the command catalog lives in
`src/Re.Product/LauncherCommandCatalog.cs`. `rl overview` is the preferred
first read for a GUI: it gathers every game that contributes an `ILauncherGame`, falls back to an
`IEcosystemReadiness`-only row for a game that has no instance model yet, and returns the account
picker in the same snapshot. A broken game becomes an unavailable row rather than failing the whole
read.

Each game row carries `installState`, a safe `installDetail`, and optional structured
`installEvidence` (`source`, `buildId`, `updatedAt`). The evidence comes from local manifests only;
it is not a percentage, a queue position, or proof of ownership. The workspace may show a build id,
but must not invent progress for an external store.

## Run every product command

The wire package stays `relauncher.v1`; the handshake's `protocol_version` is 1.
This is the first stable surface: generic command RPCs, the command event, the
module-neutral overview, game capabilities, and the prompt bridge. The legacy
game-specific RPCs remain removed rather than kept as a second path. A client
that does not match the daemon's protocol version refuses to drive it.

`relaunchd` also exposes the product command itself, so a surface never has to
reimplement a product rule or parse terminal text:

- `RunCommand(argv)` runs one bounded command and returns `succeeded`, the flat
  `fields`, `payload_json` (empty when the command has no typed payload) and
  `data_json` (the whole `data` object, including legacy root properties kept
  beside the typed payload). A command-level refusal is a normal result with
  `succeeded=false` and `error`; only a transport failure is a gRPC error.
  `RunCommand(['overview'])` is the home-screen read: the decoded `payload`
  inside `data_json` is `LauncherOverview`, with accounts plus every game's
  readiness, instances, capabilities and install evidence.
- `StartCommand(argv)` runs a command whose standard error matters while it
  works (provider sign-in, setup, a foreground repair). Each stderr line arrives
  as a `log` event, the parsed terminal result arrives as a `command` event,
  and `finished` follows. Cancellation kills the child process. A command that
  asks a question emits a `prompt` event; the surface answers it with
  `AnswerPrompt(operation_id, prompt_id, ...)`. The daemon forwards that answer
  to the child's stdin and refuses stale ids or finished operations.

The argv never contains the executable or the global `--json`/`--no-color`
flags; the daemon supplies those and rejects an argv that tries to repeat them.
`RunCommand` is bounded (currently 180 seconds) and is for reads and short
mutations. A surface must route a command declared `long-running` or
`external-handoff` through `StartCommand`; the generated form does so by hiding
its synchronous Run button for those commands. The Tools raw runner resolves the
same catalog before choosing a path.
The Flutter shell uses `rl commands` to build one generated workspace per
installed game module: readiness and instances come from `rl overview`, and every
button comes from the declared command path and parameters. The same generator
serves Minecraft, Sunrise and any future module; the raw runner in Tools covers
the low-level diagnostic commands (`plan`, `plugin`, `journal`, `kernel`,
`present`, `contain`, `kinds`, `completion`, `attach`).

## Host a GUI prompt

A GUI must not be mistaken for a redirected terminal. A host supplies an `IPrompt` implementation
whose `IsInteractive` is true (the default for a custom prompt). `IExecutionContext.CanPrompt` then
reports true even when the process has no console. The terminal prompt reports false when stdin is
redirected, and the headless fallback always reports false.

The same host services a CLI uses are the GUI's services:

- `IProgress<OperationProgress>` for live install/repair progress; snapshots carry stage, files,
  bytes, fraction and current item.
- `IPrompt.SelectAsync` for version/loader choices, `ConfirmAsync` for consent, `AskAsync` for a
  free-form value and `ShowAsync` for provider sign-in instructions.
- `IJobs` for operation lifecycle.
- `ILauncherGame` contributions for the home-screen snapshot; a game module can provide one without
  the core naming it. `rl overview` is the same aggregation a GUI host can call directly.
- `ISecretVault` for credentials; never pass credential values through a payload.

For a daemon-backed surface, the bridge is explicit:

1. `StartCommand` runs the child with `RL_PROMPT_STREAM=1` and a stdin pipe.
2. The child's `JsonPrompt` writes one `{"type":"prompt",...}` line to stderr and waits on stdin.
3. The daemon turns that line into a `prompt` event and records the pending id.
4. The surface answers with `AnswerPrompt`; the daemon writes one `promptAnswer` line to the child.
5. A stale id, a finished operation or a closed pipe is refused rather than silently choosing a
   default.

`RunCommand` remains a bounded, non-interactive call: it has no question channel. A command that
needs input must be started through `StartCommand`; the generated forms already use that path for
`long-running` and `external-handoff` commands. `ShowAsync` is informational and does not block the
child.

## Actions and consent

- Version and loader are immutable on an existing instance. Create a new instance to change them.
- `instance plan` is the pre-flight read. A command declaration names it through `preflight`; the
  generated form requires a successful preview before a selected consent effect can be submitted,
  and shows the returned sources, bytes, stages and refusal codes.
- `--yes` means source and launch consent. A GUI should use explicit `--allow-sources` and
  `--allow-launch` values instead of inferring consent from a click.
- Long installs, repairs, mod/pack applies and Java installs can be submitted to the core daemon
  (`rl daemon start`, then a submit/attach client); the daemon streams `OperationProgress` frames.
  `rl attach OP --follow` now streams those frames on standard error in machine mode, and the
  desktop Tools page uses it to follow a core-daemon operation without owning the work.
- Launch supervises the game process. A GUI that wants the game in its own process tree should call
  the launch workflow through a host instead of treating it as a fire-and-forget command.

## Not yet covered

- A reusable `Re.Host`-level GUI host library (today the composition is an executable).
- A native Windows/macOS packaged GUI; the Linux versioned bundle, desktop entry and
  install/uninstall path are covered by the gate. Visual redesign remains separate.
- Windows/macOS packaging and support.
