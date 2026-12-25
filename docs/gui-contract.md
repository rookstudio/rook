Status: current · Owner: rook · Read next: [game-module.md](game-module.md)

# GUI contract

Seam a GUI builds on. The CLI `--json` envelope is the machine contract; the typed daemon protocol
and `Re.Daemon.Client` are the supported operation transport. The in-tree Avalonia client under
`apps/desktop/` uses the typed daemon API through `Rook.Desktop.Core`.
Module contributions cover the shared Library/Play catalog, bounded forms, workspace tabs and
private exchanges through [data-only surfaces](module-surfaces.md) over the daemon. Play, Library
and optional native views use public [Desktop SDK](desktop-modules-roadmap.md) interfaces; shared
controls live in `Respect.Avalonia.UI`. Outside the trusted build, a native view requires
[explicit session approval](adr/0013-desktop-session-trust.md); data-only forms need no native view,
only a reviewed plan and per-submission consent. `ISurfaceInstallApi` plans installation and removal
separately; `ISurfaceFormApi` plans and submits one typed form change; `ISurfaceExchangeApi` runs a
declared read-only exchange directly or plans and submits an effectful one with bound consent.
Review package, destination, form or exchange effects, then follow the operation or short-lived
result. See [bundled desktop views](adr/0012-bundled-desktop-views.md) and
[module surfaces](module-surfaces.md).

## Read the same commands as the terminal

Every product command supports `--json`; the typed payload lives at `data.payload`. `fields` is
plain-text truth and script compatibility; `payload` is omitted when untyped; `payloadType` names it
and `schemaVersion` is `Re.Product.LauncherContract.Version` (2 for neutral instance/game rows),
bumped only for incompatible payload changes. Both sit beside `payload` in `data`.

```json
{
  "data": {
    "succeeded": true, "schemaVersion": 2,
    "fields": [{ "label": "Instances", "value": "main" }],
    "payload": { "instances": [{
      "id": "main", "name": "Main", "gameId": "eco:minecraft", "gameVersion": "1.21.1",
      "selected": true, "installed": true, "pendingInstall": false, "accountId": null,
      "facts": { "loader": "Fabric 0.16.9", "java": "Automatic", "memory": "512-4096 MiB" }
    }], "selectedInstanceId": "main" }
  }
}
```

A failure carries typed `ProductError` as `data.error` plus `diagnostics`:

```json
{
  "succeeded": false,
  "error": { "code": "INSTANCE_MISSING", "message": "The instance is missing.",
    "next": "rl minecraft instance create --help", "details": { "instance": "main" } },
  "diagnostics": [{ "code": "INSTANCE_MISSING", "severity": "error",
    "message": "The instance is missing.", "hint": "Create it first.",
    "next": ["minecraft", "instance", "create"] }]
}
```

`ProductError` carries stable machine `code`, human `message`, `next` command text and optional
non-secret `details`; `diagnostics.next` is argv without executable. A GUI renders code/hint/run
action and never branches on human messages. `DoctorFinding` follows the same shape with `Message`
and `Details`; doctor payloads copy both into diagnostics.

### Command catalog

`rl commands` is a platform command returning every loaded declaration:

```json
{ "data": { "payload": { "commands": [{
  "id": "re.product/minecraft.instance.create", "path": ["minecraft", "instance", "create"],
  "summary": "Create a named Minecraft instance", "description": null,
  "examples": ["rl minecraft instance create ..."], "execution": "standard", "preflight": null,
  "payloadType": "LauncherInstanceView", "params": [{
    "name": "name", "kind": "Argument", "wireType": "String", "required": true,
    "position": 0, "longName": null, "shortName": null, "help": "A name for the new instance.",
    "enumValues": [], "effect": null }] }] } } }
```

A desktop client consumes typed payloads directly over the daemon; no custom payload schema lives
here. Third-party payloads stay raw maps for their adapter; a known type with a newer
`schemaVersion` is refused rather than coerced. Typed payloads use `[Payload(typeof(...))]`; the
catalog carries the type name resolved by `CommandPayloadTypeTests` (optional). `execution` is
routing metadata: `standard`, `read-only`, `long-running`, `external-handoff`. Param `effect`:
`network`, `process`, `write`, `delete` for consent display. Optional `preflight` names a read-only
plan command; forms run it with the same values and do not submit consent-bearing commands until
preview succeeds. None of these fields authorize; commands still refuse without flags.

A desktop client derives paths/forms from the catalog and never names a game command. The module
workspace reuses the catalog for `module install|verify|update|remove` and plain `module audit`.
Package arguments declare `File`, so forms offer browse; backend accepts archive or directory.
After changes the surface refreshes overview/catalog (a new game adds a workspace/root). Discovery
renders `module registry list`; install runs `module registry install <id>`.

### Payload-bearing commands

Each entry is `command` → `data.payload` type. Every command below is a declared platform surface.

| Commands | Payload type(s) |
|---|---|
| `rl overview` | `LauncherOverview` (accounts + every game status/setup/evidence/capabilities/instances) |
| `rl status` | `LauncherGameList` (rows `LauncherGameView`: setup, install, instances, play-time) |
| `rl account login/show/refresh`; `rl account list`; `rl account use` | `LauncherAccountView`; `LauncherAccountList`; `LauncherAccountSelection` |
| `rl minecraft instance list` / `show/create/use/rename/configure` | `LauncherInstanceList` / `LauncherInstanceView` |
| `rl minecraft instance plan` / `install/repair` / `launch` / `play` | `LauncherInstallPlanView` / `LauncherInstallResult` / `LauncherLaunchResult` / `LauncherPlayView` |
| `rl minecraft version list` / `show` | `LauncherVersionList`/`LauncherLoaderVersionList`; `LauncherVersionView`/`LauncherLoaderVersionView` |
| `rl minecraft status` | `Re.Module.Minecraft.StatusView` |
| `rl minecraft java list` / `select`/`java doctor` / `install` | `LauncherJavaRuntimeList` / `LauncherJavaRuntimeView` / `LauncherJavaInstallView` |
| `rl minecraft pack inspect` / `import` / `export` | `LauncherPackView` / `LauncherPackImportView` / `LauncherPackExportView` |
| `rl minecraft snapshot create` / `list` / `restore` / `delete` | `LauncherSnapshotView` / `LauncherSnapshotList` / `LauncherSnapshotRestoreView` / `LauncherSnapshotDeleteView` |
| `rl minecraft store collect` | `LauncherStoreCollectionView` |
| `rl sunrise status` / `instances` / `show` / `versions` / `accounts` / `mods` | `SunriseStatusView` / `SunriseInstanceList` / `SunriseInstanceView` / `SunriseVersionList` / `SunriseAccountView` / `SunriseModList` |
| `rl sunrise install/prepare/setup` | `SunriseResultView` |
| `rl game update list` / `check` / `apply` | `LauncherGameUpdateList` / `GameUpdateCheck` / `GameUpdateResult` |
| `rl game verify/repair`; `rl game versions list`; `rl game update policy` | `GameVerifyResult`; `LauncherGameVersionList`; `LauncherGameUpdatePolicyView` |
| `rl content list` / `search` / `plan` / `show` | `LauncherContentProfileList` / `LauncherContentPackageList` / `ContentResolution` / `ContentProfile` |
| `rl content enable/disable` / `order` / `sort` | `ContentProfile` (returned authoritative after write) |
| `rl content status` / `diff` / `deploy` / `verify` / `purge` | `ContentDeploymentState` / `ContentDeploymentPlan` / `ContentDeploymentResult` / `LauncherContentDeploymentVerification` / `ContentDeploymentResult` |
| `rl saves list` / `create` / `restore` / `delete` | `LauncherSaveSetList` / `SaveSnapshot` / `SaveRestore` / `SaveSnapshot` |
| `rl stats summary` / `game` / `sessions` / `current` / `export` / `clear` | `PlayStatsSummary` / `GameStats` / `PlaySessionList` / `PlaySessionList` / `PlayStatsExportView` / `PlayStatsClearView` |
| `rl ops list` | `LauncherOperationListView` |
| `rl settings list` / `get`/`set` | `LauncherSettingsList` / `LauncherSettingView` |
| `rl update check` / `apply`; `rl doctor` | `LauncherUpdateView` / `LauncherUpdateApplyView`; `LauncherDoctorView` |
| `rl module list` / `audit` | `ModuleListView` / `ModuleAuditView` |
| `rl module registry list/verify` / `install` | `ModuleRegistryView` / `ModuleRegistryInstallView` |
| `rl module new` | `ModuleNewView` (command does not declare `payloadType` yet) |
| `rl share list` / `targets` | `LauncherShareProfileList` / `LauncherShareTargetList` |
| `rl share create/show/refresh` / `code` / `preview` / `import` | `LauncherShareProfileView` / `LauncherShareCodeView` / `LauncherSharePreviewView` / `LauncherShareImportView` |
| `rl share update` / `sync` / `policy` / `rollback` / `publish` | `LauncherShareCheckView` / `LauncherShareSyncView` / `LauncherShareProfileView` / `LauncherShareRollbackView` / `LauncherSharePublishView` |
| `rl targets list` / `use`/`create`/`delete` / `checkpoint` / `checkpoints` / `restore` | `LauncherGameTargetList` / `LauncherGameTargetView` / `LauncherGameTargetCheckpointView` / `LauncherGameTargetCheckpointList` / `LauncherGameTargetCheckpointView` |

Share preview carries `files` as per-file diff; `required` entries are locked and the desktop passes
remaining ids as `--skip` to preview and import so `planId` binds the selection (`planId` required
before Join enables). `rl share publish` always takes `--to PATH`. `rl share code` prints only the
bare code on stdout when redirected and `--out` omitted (or `--out -` on a terminal); the human
panel moves to stderr. A caller wanting the panel must not redirect stdout or pass `--out -`.

Payload records: `src/Re.Module.Contracts/Product/LauncherContract.cs`, `GameStatus.cs`,
`PlayStats.cs`; game-specific payloads in
`LauncherSurfacePayloads.cs`; catalog in `LauncherCommandCatalog.cs`. `LauncherInstanceView` is
game-neutral; game display data goes in `Facts`. Module payloads live with commands in
`src/Re.Modules/Management/ModuleManagementPlugin.cs`. `rl overview` inspects each registered
`IGameStatus` once and returns the account picker in the same snapshot. A game with no instance
model has empty `instances` and `capabilities.contributesInstances=false`; a broken game becomes an
unavailable row, not a failed read.

Mod tables come from `rl content list|show`: `ContentProfile` has `entries` with stable `id`,
`order` (zero-based active position or null), `enabled`, `dependencies`, plus `conflicts`/`warnings`
for the installed set. `profile.edit` lists supported mutations (`enabled`, `order`, `sort`);
surfaces render only those. Mutations go through `rl content enable|disable|order|sort --yes` and
return the updated profile. No edit capability → `content.no-edit`; unsupported edit →
`content.edit-unsupported`. Game install is separate: `GameUpdateCheck` has installed/available
version, `mandatory`, `source`, `externalCommand` (when the game's launcher owns patching, `apply`
returns `game-update.not-owned`; surface runs the command). `GameVerifyResult` has `complete`,
`checked`, `missing`, `repaired` and per-file findings with stable `kind`; `checksKind` (`files`,
`presence`, `manifest`) says what was counted. Repair never moves version. Each game row has
`installState`, safe `installDetail`, optional `installEvidence` (`source`, `buildId`, `updatedAt`)
from local manifests only; never invent progress for an external store. The machine contract carries
no game-shaped message; games reach surfaces via the same typed payload JSON.

## Run every product command

Every command has a bounded one-shot `--json` result; the typed daemon protocol is the only daemon
transport. Endpoint layout: Unix `daemon.sock` + per-run `daemon.token` under
`$XDG_RUNTIME_DIR/rook` (or `$XDG_DATA_HOME/rook/run`), override `ROOK_RL_DAEMON_SOCKET`; Windows
`%LOCALAPPDATA%\rook\run\daemon.endpoint` (port + token). Unix modes `0600`/`0700`; Windows uses
profile ACL. Handshake carries token, wire/API versions, module contract and required capabilities.
Missing/wrong token = `daemon.unauthorized`; skew = `daemon.protocol-mismatch` /
`daemon.api-incompatible` or `daemon.restart-required`. No TLS; per-run token is the credential,
regenerated each start and re-read per connection.

The daemon owns execution, operation ledger, durable recovery and event history; surfaces never
reimplement rules, parse terminal text or run children. Bounded reads/short mutations are one-shot;
long installs/repairs/mod applies/Java installs run as operations streaming progress, log, prompt
and terminal events. A surface may detach without cancelling; only explicit cancel stops work.
Streams use structured flags (`RL_PROGRESS_STREAM=1`, `RL_PROMPT_STREAM=1`); a prompt answer is
accepted only for an open prompt of the same operation. Limits are advertised in the handshake. The
daemon merges kernel operations and command sessions in `ops list` (newest first); restart exposes
retained terminal operations and marks interrupted work recovery-required.

`rl commands` describes every path/parameter; a surface must route `long-running` and
`external-handoff` commands through an operation (forms hide synchronous Run). One generated
workspace per installed game; a raw runner covers low-level diagnostics (`plan`, `plugin`, `journal`,
`kernel`, `present`, `contain`, `kinds`, `completion`, `attach`).

## Host a GUI prompt

A GUI supplies an `IPrompt` with `IsInteractive` true (default for custom prompts), so
`IExecutionContext.CanPrompt` is true without a console. Terminal prompts report false when stdin
is redirected; headless fallback always false. Shared host services: `IProgress<OperationProgress>`
(stage, files, bytes, fraction, current item); `IPrompt.SelectAsync`/`ConfirmAsync`/`AskAsync`/
`AskSecretAsync`/`ShowAsync` (secret input obscured and returned as text, never logged/echoed);
`IJobs`; `IGameStatus` via `AddGame` (`rl overview` is the same aggregation; wire projection
`LauncherGameView`; `selectedSubject` and `facts` carry non-instance selections; `stats` is
platform play-time from launch boundary); `IServerBrowser` feeds `rl servers` with generated
`LauncherServerBrowserList`; `ISecretVault` for credentials, never payloads.

Daemon prompt bridge: operation runs child with `RL_PROMPT_STREAM=1` and stdin pipe; child
`JsonPrompt` writes one `{"type":"prompt",...}` line to stderr and waits; daemon turns it into a
prompt event with pending id; surface answers; daemon writes one `promptAnswer` line. Stale id,
finished operation or closed pipe is refused, never defaulted. One-shot results have no question
channel; input-needing commands run as operations. `ShowAsync` is informational and does not block.

## Actions and consent

Forms with effects require "I authorize these effects for this run" before submit enables; preflight
remains visible; consent is per submission, not remembered.

- Version/loader are immutable on an existing instance; create a new one to change.
- A surface form is reviewed through `ISurfaceFormApi`; submit only after a matching `ConsentGrant`
  bound to the owner, exact form/item, revision, effect set and canonical inputs. The confirmation
  shows the reviewed change and effects before granting. Raw inputs are never persisted or logged,
  cancellation and stale revisions submit nothing, and a fresh read/refresh follows invalidation.
  Native-view session approval is separate and grants no form submission. Form calls require the
  daemon `SurfaceForm` capability and negotiated API minor; an older connection refuses them before
  sending.
- A private surface exchange follows the same split through optional `ISurfaceExchangeApi`. The
  provider declares each action's effect tokens; read-only actions run directly and return a
  short-lived sensitive result that is never persisted, recorded in overview/history/logs, or
  cached as surface state. An effectful action refuses direct execution with `consent.required`:
  resolve `PlanSurfaceExchangeAsync` (no provider invocation, no input echo), review the exact
  surface, action, item, revision, input, sorted options and declared effects, then submit the
  identical request with a matching `ConsentGrant` to `SubmitSurfaceExchangeAsync`. Stale state,
  changed declarations, unknown actions/effects, oversize input/output and cancellation refuse
  without writing or starting a process; raw inputs/options are redacted from errors. Desktop views
  reach this only through `DesktopSurfaceContext.ExchangeAsync`, never by shelling out or invoking a
  provider; exchange calls require the daemon `SurfaceExchange` capability and its negotiated API
  minor.
- `instance plan` is the pre-flight read (`preflight` in declarations); forms require successful preview before consent-bearing submit and show sources, bytes, stages and refusal codes.
- `--yes` means source + launch consent; a GUI should use explicit `--allow-sources`/`--allow-launch` instead of inferring from clicks.
- Long installs/repairs/mod applies/Java installs run as daemon operations; `rl attach OP --follow` streams frames on stderr. Launch supervises the game process; a GUI wanting it in its own process tree calls the launch workflow through a host rather than fire-and-forget.

## Not yet covered

A reusable `Re.Host`-level GUI host library, an independently packaged release of the in-tree
`Respect.Avalonia.UI` controls, signed desktop distribution and Windows/macOS desktop support.
