# GUI contract

Status: current · Owner: rook · Read next: [game-module.md](game-module.md)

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
    "schemaVersion": 2,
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
          "selected": true,
          "installed": true,
          "pendingInstall": false,
          "accountId": null,
          "facts": {
            "loader": "Fabric 0.16.9",
            "java": "Automatic",
            "memory": "512-4096 MiB",
            "branch": "stable"
          }
        }
      ],
      "selectedInstanceId": "main"
    }
  }
}
```

`fields` remain the plain-text truth and the compatibility surface for existing scripts. `payload`
is omitted when a command has no typed shape yet. `payloadType` names that shape and `schemaVersion`
is `Re.Product.LauncherContract.Version` (`2` for the neutral instance view and the single game
row); bump it only for an incompatible payload change. Both are carried beside `payload` in `data`,
so a surface never has to infer the shape from the command it ran. A failing command carries the
typed `ProductError` as `data.error`, with the normalized `diagnostics` array beside it:

```json
{
  "succeeded": false,
  "error": {
    "code": "INSTANCE_MISSING",
    "message": "The instance is missing.",
    "next": "rl minecraft instance create --help",
    "details": { "instance": "main" }
  },
  "diagnostics": [
    {
      "code": "INSTANCE_MISSING",
      "severity": "error",
      "message": "The instance is missing.",
      "hint": "Create it first.",
      "next": ["minecraft", "instance", "create"]
    }
  ]
}
```

`ProductError` carries the stable machine `code`, the human `message`, the `next` command as text
and optional non-secret `details`. The `diagnostics` entry normalizes the same failure for a
transport caller: its `next` is argv without the executable. A GUI renders the code, hint and a run
action; it never branches on the human `error` message. A `DoctorFinding` follows the same shape at
the probe level with `Message` and `Details`, and the doctor payload copies both into each
diagnostic.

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
          "payloadType": "LauncherInstanceView",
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

The generated Dart models and the JSON schema live in
`apps/desktop/lib/src/domain/payloads.g.dart` and `protocol/payload-schemas.json`; both are produced
by `tools/Re.PayloadGen` from the declared payload records and checked in the gate with
`scripts/check-gui-payloads.sh`. The generator follows nested records, arrays and dictionaries and
emits one `fromJson`/`toJson` class per reachable type plus the payload dispatcher. The generator
reads the launcher assemblies and every official module manifest/assembly discovered from the
sibling `rook-modules` and `rook-games` checkouts and unions their declared payload roots. A
third-party module payload not in that union stays a raw map for its own adapter; a known type with
a newer `schemaVersion` is refused rather than coerced.

A game module contributes this metadata through its normal command declarations. A typed payload
is declared with `[Payload(typeof(...))]`; the catalog carries the resulting type name.
`payloadType`, when present, names a loaded type that the suite resolves
(`CommandPayloadTypeTests`); it is optional, so a command without a typed payload omits the field
and a surface must not infer that `data.payload` exists from its absence. `execution` is routing metadata: `standard`, `read-only`, `long-running` or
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
| `rl overview` | `LauncherOverview` | Home screen in one read: accounts plus every game's status (setup, install evidence, capabilities, instances) |
| `rl status` | `LauncherGameList` | Every game's status as a `LauncherGameView` row: setup steps, install state, instances and the platform play-time block, not a setup-only list |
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
| `rl minecraft status` | `Re.Module.Minecraft.StatusView` | Minecraft-specific overview (already typed before the envelope change) |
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
| `rl game update list` | `LauncherGameUpdateList` | Games whose install can be updated; with `--check`, each one's answer |
| `rl game update check` | `GameUpdateCheck` | Installed vs available client version, mandatory flag, source and the external command when the game's own launcher patches |
| `rl game update apply` | `GameUpdateResult` | Install update outcome with the from/to versions and the steps that ran |
| `rl game verify` / `repair` | `GameVerifyResult` | Declared-file findings (kind, path, repaired) and the integrity verdict |
| `rl game versions list` | `LauncherGameVersionList` | Versions a game can install, with channel, label, source and which one is installed |
| `rl game update policy` | `LauncherGameUpdatePolicyView` | Strict or lenient: what a failed mandatory check means at launch |
| `rl content list` | `LauncherContentProfileList` | Every game's installed content profile |
| `rl content search` | `LauncherContentPackageList` | One instance's catalog results |
| `rl content plan` | `ContentResolution` | Exact packages and conflicts before any install |
| `rl content show` | `ContentProfile` | One instance's installed content: order, enabled state, conflicts and the edits its game allows |
| `rl content enable` / `disable` | `ContentProfile` | Toggle result, already re-read after the write |
| `rl content order` | `ContentProfile` | New load order, already re-read after the write |
| `rl content sort` | `ContentProfile` | The game's own computed order, already re-read after the write |
| `rl content status` | `ContentDeploymentState` | Shallow inventory of one instance's owned, modified, missing and untracked files, conflicts and revision |
| `rl content diff` | `ContentDeploymentPlan` | File operations, conflicts and the plan hash a deploy can pin; no writes |
| `rl content deploy` | `ContentDeploymentResult` | Consented apply of the game's desired file set; counts of links, backups and removals |
| `rl content verify` | `LauncherContentDeploymentVerification` | Deep re-hash verdict: `ok`, counts, findings and warnings; a drift result still succeeds as a command |
| `rl content purge` | `ContentDeploymentResult` | Removal of owned files and restoration of displaced backups; `--force` only widens the owned set |
| `rl saves list` | `LauncherSaveSetList` | Save sets and snapshot counts |
| `rl saves create` | `SaveSnapshot` | New platform save restore point |
| `rl saves restore` | `SaveRestore` | Restore outcome with its safety snapshot |
| `rl saves delete` | `SaveSnapshot` | Deleted restore point |
| `rl stats summary` | `PlayStatsSummary` | Local totals, today/week/month, every game aggregate and live sessions |
| `rl stats game` | `GameStats` | One game's aggregate and per-instance breakdown |
| `rl stats sessions` | `PlaySessionList` | Retained session history, newest first |
| `rl stats current` | `PlaySessionList` | Sessions still running |
| `rl stats export` | `PlayStatsExportView` | JSON export path and counts |
| `rl stats clear` | `PlayStatsClearView` | Cleared ledger counts |
| `rl ops list` | `LauncherOperationListView` | Operations the daemon hosts |
| `rl settings list` | `LauncherSettingsList` | Durable product settings with effective value and source |
| `rl settings get` / `set` | `LauncherSettingView` | One setting; env > store > default precedence |
| `rl update check` | `LauncherUpdateView` | Signed manifest check, channel and availability |
| `rl update apply` | `LauncherUpdateApplyView` | Verified archive staged into the CLI root |
| `rl doctor` | `LauncherDoctorView` | Health verdict and every probe finding, each with `message` and structured `details` |
| `rl module list` | `ModuleListView` | Installed modules with kind and origin (`bundled`/`user`), the writable root and bundled roots, verified trust evidence, permissions, declared capabilities, diagnostics and the trusted-code warning |
| `rl module audit` | `ModuleAuditView` | Non-executing manifest trust audit across bundled and user roots, with module origin and the trusted-code warning |
| `rl module registry list` / `verify` | `ModuleRegistryView` | Signed registry offers, display metadata, optional/default flags, dependencies, installed state and the trusted-code warning |
| `rl module registry install` | `ModuleRegistryInstallView` | Packages written by a registry install, with source, freshness and skipped/bundled notes in the flat fields |
| `rl module new` | `ModuleNewView` | Generated module root, project, tests, entry and group (the command does not currently declare `payloadType`) |
| `rl share list` | `LauncherShareProfileList` | Every owned and followed shared profile |
| `rl share targets` | `LauncherShareTargetList` | Local targets the installed games can export |
| `rl share create` / `show` / `refresh` | `LauncherShareProfileView` | Captured or refreshed profile detail |
| `rl share code` | `LauncherShareCodeView` | One-line code for clipboard or file output |
| `rl share preview` | `LauncherSharePreviewView` | Consent dialog: steps, sources, per-file rows, bytes, conflicts and plan id |
| `rl share import` | `LauncherShareImportView` | Materialized profile and local target |
| `rl share update` | `LauncherShareCheckView` | One profile's feed state or applied update |
| `rl share sync` | `LauncherShareSyncView` | Per-profile results of a tracked run |
| `rl share policy` | `LauncherShareProfileView` | Auto-apply permission for one followed profile |
| `rl share rollback` | `LauncherShareRollbackView` | Restored generation and adapter result |
| `rl share publish` | `LauncherSharePublishView` | Published file, feed path and whether publish refreshed |
| `rl targets list` | `LauncherGameTargetList` | Canonical instances, profiles and global targets |
| `rl targets use` | `LauncherGameTargetView` | Activated target after the game's own rule runs |
| `rl targets create` | `LauncherGameTargetView` | New target through the game's lifecycle rule |
| `rl targets delete` | `LauncherGameTargetView` | Deleted target after explicit confirmation |
| `rl targets checkpoint` | `LauncherGameTargetCheckpointView` | Platform checkpoint before a mutation |
| `rl targets checkpoints` | `LauncherGameTargetCheckpointList` | Local checkpoints, newest first |
| `rl targets restore` | `LauncherGameTargetCheckpointView` | Verified checkpoint restore |

The share preview carries `files` as the per-file diff; `required` entries are locked and the
desktop passes the remaining `id`s as `--skip` to both preview and import so `planId` binds the
exact selection. `planId` is required by the desktop before it enables Join.

`rl share publish` always takes `--to PATH`; there is no feed-less publish form. `rl share code`
prints only the bare transfer code on stdout when stdout is redirected and `--out` is omitted, or
when `--out -` is passed on a terminal; its human panel moves to stderr in both cases. A caller
that always wants the panel must not redirect stdout and must omit `--out -`.

The payload records live in `src/Re.Module.Contracts/Product/LauncherContract.cs`,
`src/Re.Module.Contracts/Product/GameStatus.cs` and `src/Re.Module.Contracts/Product/PlayStats.cs`
(re-exported by `src/Re.Product/TypeForwards.cs`);
`src/Re.Product/LauncherSurfacePayloads.cs` carries the game-specific payloads and the command
catalog lives in `src/Re.Product/LauncherCommandCatalog.cs`. `LauncherInstanceView` is deliberately
game-neutral: game-specific display data goes in its `Facts` dictionary, not in new columns every
game must imitate. The `Module*` payloads (`ModuleListView`, `ModuleAuditView`,
`ModuleRegistryView`, `ModuleRegistryInstallView`, `ModuleNewView` and their nested rows) live with
their commands in `src/Re.Modules/Management/ModuleManagementPlugin.cs`. `rl overview` is the
preferred first read for a GUI: it inspects every `IGameStatus` a module registered through
`AddGame` exactly once and returns the account picker in the same snapshot. A game with no instance
model is a row with an empty `instances` list and `capabilities.contributesInstances=false`, never a
synthetic instance. A broken game becomes an unavailable row rather than failing the whole read.

A mod table is built from `rl content list` or `rl content show`: each `ContentProfile` carries
`entries` with a stable `id`, `order` (zero-based position in the game's active sequence, null when
the entry is inactive or the game has no order), `enabled`, `dependencies`, and the profile's
`conflicts` and `warnings` for the installed set, not for a preview plan. `profile.edit` says which
mutations that game really supports (`enabled`, `order`, `sort`); a surface renders only those
affordances and never infers an edit from the presence of rows. Mutations go back through
`rl content enable|disable|order|sort` with `--yes`, and each returns the profile as it stands after
the write, so a surface refreshes without a second read. A game with content but no edit capability
answers `content.no-edit`; a game that supports some edits answers `content.edit-unsupported` for
the others. The desktop game workspace renders exactly this: `ModsPanel` in
`apps/desktop/lib/src/ui/mods_panel.dart` is game-neutral and draws a profile's rows, its drag
handles, its toggles and its conflict banner from the payload alone.

The game-install surface is separate from content on purpose. `GameUpdateCheck` answers one
question — is the installed client the version the game's own source expects — and carries
`mandatory` (the ecosystem rule that makes any other version unusable), `source`, and
`externalCommand` when the game's own launcher owns the patch transport, in which case `apply`
answers `game-update.not-owned` and a surface runs the named command instead. `GameVerifyResult`
is the integrity answer: `complete`, `checked`, `missing`, `repaired` and per-file findings with a
stable `kind`, so a table can mark a row without parsing prose. `checksKind` (`files`, `presence`,
`manifest`) says what the count counted, because two games' numbers are not comparable. A repair
never moves the version. The desktop renders this as the client card in
`apps/desktop/lib/src/ui/client_update_card.dart`: check, selectable versions, verify findings and
the hand-off button, all driven by these payloads.
The desktop can render both from the payload alone; the mod table is unrelated and stays content.

The gRPC wire carries no game-shaped message. The home-screen read is
`RunCommand(['overview'])`: the shell decodes `data.payload` (`LauncherOverview`) into its own
plain models under `apps/desktop/lib/src/domain`. Adding a product payload therefore never changes
the protocol; a game with richer state reaches the surface through the same generic
`RunCommand`/`StartCommand` payload JSON.

Each game row carries `installState`, a safe `installDetail`, and optional structured
`installEvidence` (`source`, `buildId`, `updatedAt`). The evidence comes from local manifests only;
it is not a percentage, a queue position, or proof of ownership. The workspace may show a build id,
but must not invent progress for an external store.

## Run every product command

The wire package stays `rook.v1`; the handshake's `protocol_version` is 1.
The wire carries the handshake, generic command RPCs, the command event, the operation list and
the prompt bridge. The home-screen snapshot is not a typed RPC: the shell reads it with
`RunCommand(['overview'])` and decodes `data.payload`. Legacy game-specific RPCs remain removed
rather than kept as a second path, and no new game-shaped message replaces them.

Every RPC must carry the daemon's per-run token in the `x-rook-token` metadata header. The
daemon writes 32 random bytes as 64 lowercase hex characters to the first of `--token-file`,
`$RL_PROFILE/run/rook/daemon.token`, `ROOKD_TOKEN_FILE`,
`$XDG_RUNTIME_DIR/rook/daemon.token`, `$XDG_STATE_HOME/rook/daemon.token`,
`$HOME/.local/state/rook/daemon.token`, or on Windows `%LOCALAPPDATA%\rook\daemon.token`, with
`rookd.pid` beside it. Unix files use `0600` and a `0700` parent; Windows relies on the user
profile ACL. A missing or wrong token is `UNAUTHENTICATED`; the daemon is loopback-only
and has no TLS, so the token file is the credential. A client that does not match the daemon's
protocol version refuses to drive it, and the server likewise rejects a mismatched `Hello` with
`FAILED_PRECONDITION`, naming both versions. The edge port is `47654` by default; `ROOKD_PORT`
selects an isolated edge for a developer profile.

`rookd` is the gRPC edge in front of the CLI's own daemon (`rl daemon run`), so a surface never
has to reimplement a product rule, parse terminal text or run a child. The edge keeps the token and
the gRPC limits; command execution and the operation ledger belong to the core daemon. On Unix the
edge reaches it over a Unix socket (`RL_PROFILE` runtime root, then `ROOK_RL_DAEMON_SOCKET`, then
`$XDG_RUNTIME_DIR/rook/daemon.sock`, then `$XDG_DATA_HOME/rook/run/daemon.sock`). On Windows the
profile or `ROOK_RL_DAEMON_SOCKET` names the endpoint record, defaulting to
`%APPDATA%\rook\run\daemon.endpoint`; the record carries a loopback port and a per-run token. When
the endpoint is absent it starts `rl daemon run` once.

- `RunCommand(argv)` runs one bounded command and returns `succeeded`, the flat
  `fields`, `payload_json` (empty when the command has no typed payload) and
  `data_json` (the whole `data` object, including legacy root properties kept
  beside the typed payload). A command-level refusal is a normal result with
  `succeeded=false` and a typed `error` object; only a transport failure is a gRPC error.
  `RunCommand(['overview'])` is the home-screen read: the decoded `payload`
  inside `data_json` is `LauncherOverview`, with accounts plus every game's
  status, instances, capabilities and install evidence. `succeeded=false` results
  carry the typed `ProductError` in `data.error` and the normalized
  `diagnostics` array.
- `StartCommand(argv)` runs a command whose standard error matters while it
  works (provider sign-in, setup, a foreground repair). Each stderr line arrives
  as a `log` event, the parsed terminal result arrives as a `command` event,
  and `finished` follows. Cancellation kills the child process. A command that
  asks a question emits a `prompt` event; the surface answers it with
  `AnswerPrompt(operation_id, prompt_id, ...)`. The daemon forwards that answer
  to the child's stdin and refuses stale ids or finished operations.
  A stderr line shaped as `{"type":"log","level":"warn","message":"..."}` becomes
  a log event carrying that level; any other non-progress line remains an `info`
  log event. `rl hytale logs follow --background` and its Minecraft counterpart
  use this frame, so `attach --follow` can stream redacted records without
  reparsing terminal text.

  The daemon writes one durable record when a command session reaches any terminal: summary, status,
error, exit code and its bounded frames. On startup it loads the newest records, lists them beside
live work and replays their frames into the event hub, so Activity and `attach` survive a daemon
restart. Live child processes still do not survive; the record says the operation ended, not that
its work continued.

The core daemon starts `StartCommand` children with `RL_PROGRESS_STREAM=1` and
  `RL_PROMPT_STREAM=1`, so structured progress frames and prompt lines arrive as
  `Progress` and `Prompt` events rather than being parsed out of prose. In the
  core, `RL_PROGRESS_STREAM=1` forces machine progress on standard error even
  when stdout is a terminal; when the variable is unset, redirected stdout also
  turns it on; `RL_PROGRESS_STREAM=0` suppresses it. `RunCommand` children do not
  get either variable and have no progress or prompt channel.

Limits apply to the core daemon: `StartCommand` has a 30-minute wall clock, at
most 8 live command sessions run at once (a further start is
`RESOURCE_EXHAUSTED`), captured stdout is capped at 4 MiB and stderr at 1 MiB,
and per-operation event history is bounded at 2048 frames. The edge's
`SIGINT`/`SIGTERM` stops accepting and drains in-flight RPCs; command children
belong to the core daemon and keep running, so a surface reattaches and resumes
`WatchEvents` from its last sequence. `ListOperations` is the core daemon's merged
ledger: kernel operations and command sessions in one list, newest started first.

`rookd` retries the core daemon after a crash: a socket that stopped listening is treated as a
dead core, one autostart is serialized across concurrent RPCs, and the client re-reads the token on
every call because the edge regenerates it per run. The Flutter controller reconnects an operation
stream from its last delivered sequence with bounded backoff.

The argv never contains the executable or the global `--json`/`--no-color`
flags; the daemon supplies those and rejects an argv that tries to repeat them.
`RunCommand` is bounded (currently 180 seconds) and is for reads and short
mutations. A surface must route a command declared `long-running` or
`external-handoff` through `StartCommand`; the generated form does so by hiding
its synchronous Run button for those commands. The Tools raw runner resolves the
same catalog before choosing a path.
The Flutter shell uses `rl commands` to build one generated workspace per
installed game module: game status and instances come from `rl overview`, and every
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
  free-form value, `AskSecretAsync` for a password or one-time code, and `ShowAsync` for provider
  sign-in instructions. A `secret` prompt must be rendered with obscured input and sent back as
  `text`; a surface must not echo it into logs or history.
- `IJobs` for operation lifecycle.
- `IGameStatus` contributions for the home-screen snapshot; a game module registers one with
  `AddGame` and the core never names it. `rl overview` is the same aggregation a GUI host can call
  directly, and the wire projection is `LauncherGameView`. `selectedSubject` and `facts` carry a
  server/branch/account selection that is not an instance; a surface renders them without parsing
  game-specific strings. `stats` is the platform play-time block for the same game; it comes from
  the launch boundary, not from the game's own counter.
- `IServerBrowser` contributions feed `rl servers`; its `LauncherServerBrowserList` payload has a
  generated desktop renderer, so a new server-oriented game needs no Dart code.
- `ISecretVault` for credentials; never pass credential values through a payload.

For a daemon-backed surface, the bridge is explicit:

1. `StartCommand` forwards to the core daemon, which runs the child with `RL_PROMPT_STREAM=1` and a
   stdin pipe.
2. The child's `JsonPrompt` writes one `{"type":"prompt",...}` line to stderr and waits on stdin.
3. The core daemon turns that line into a `prompt` event and records the pending id.
4. The surface answers with `AnswerPrompt`; the edge forwards it and the core daemon writes one
   `promptAnswer` line to the child.
5. A stale id, a finished operation or a closed pipe is refused rather than silently choosing a
   default.

`RunCommand` remains a bounded, non-interactive call: it has no question channel. A command that
needs input must be started through `StartCommand`; the generated forms already use that path for
`long-running` and `external-handoff` commands. `ShowAsync` is informational and does not block the
child.

## Actions and consent

A generated form that selects an effect must also switch "I authorize these effects for this run"
before any submit button enables; the preflight result remains visible while consent is granted.
The choice is per form submission, not remembered across commands.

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
