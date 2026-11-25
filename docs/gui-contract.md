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

The payload records live in `src/Re.Product/LauncherContract.cs`. `rl overview` is the preferred
first read for a GUI: it gathers every game that contributes an `ILauncherGame`, falls back to an
`IEcosystemReadiness`-only row for a game that has no instance model yet, and returns the account
picker in the same snapshot. A broken game becomes an unavailable row rather than failing the whole
read.

## Host a GUI prompt

A GUI must not be mistaken for a redirected terminal. A host supplies an `IPrompt` implementation
whose `IsInteractive` is true (the default for a custom prompt). `IExecutionContext.CanPrompt` then
reports true even when the process has no console. The terminal prompt reports false when stdin is
redirected, and the headless fallback always reports false.

The same host services a CLI uses are the GUI's services:

- `IProgress<OperationProgress>` for live install/repair progress; snapshots carry stage, files,
  bytes, fraction and current item.
- `IPrompt.SelectAsync` for version/loader choices, `ConfirmAsync` for consent, `ShowAsync` for
  provider sign-in instructions.
- `IJobs` for operation lifecycle.
- `ILauncherGame` contributions for the home-screen snapshot; a game module can provide one without
  the core naming it. `rl overview` is the same aggregation a GUI host can call directly.
- `ISecretVault` for credentials; never pass credential values through a payload.

The current in-process composition is `src/Re.Cli.App/Program.cs`. A GUI host should build the same
`PluginHost` with its own prompt and progress, not shell out for every query. Until a reusable host
library exists, `rl --json` is the stable fallback seam.

## Actions and consent

- Version and loader are immutable on an existing instance. Create a new instance to change them.
- `instance plan` is the pre-flight read. Show its sources, bytes, stages and refusal codes before
  granting `--allow-sources` or `--yes`.
- `--yes` means source and launch consent. A GUI should use explicit `--allow-sources` and
  `--allow-launch` values instead of inferring consent from a click.
- Long installs, repairs, mod/pack applies and Java installs can be submitted to the daemon
  (`rl daemon start`, then a submit/attach client); the daemon streams `OperationProgress` frames.
  A GUI can attach, detach and re-attach without owning the work.
- Launch supervises the game process. A GUI that wants the game in its own process tree should call
  the launch workflow through a host instead of treating it as a fire-and-forget command.

## Not yet covered

- Typed payloads for mods, packs, snapshots, Java and doctor results.
- A reusable `Re.Host`-level GUI host library (today the composition is an executable).
- A stable packaged GUI; the Flutter shell and Rust adapter are early but drive real operations.
- Windows/macOS packaging and support.
