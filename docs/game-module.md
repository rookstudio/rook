# Add a game module

Status: current · Owner: rook · Read next: [module-sdk.md](module-sdk.md)

The base artifact has no game module. A game arrives as a startup module under `modules/`: one
project, one manifest, one `ILauncherModule` implementation. The core discovers it from
`modules/<id>/module.json` at startup; it never references the module project. Game modules are
published separately from the launcher archive and installed into
`$XDG_DATA_HOME/rook/user-modules`, so a launcher upgrade never removes a game.

This is the checklist for the next compiled game. Minecraft, Sunrise, Terraria, RimWorld, SS14,
DRG and Hytale are the compiled shipping examples: a launcher-managed ecosystem, a direct-download
ecosystem, a Steam-only game, a store-less game with game-owned mods, a server-driven client, a
Steam game with an external mod loader, and an offline-first client. Valheim and R.E.P.O. are
curated data packs in the `recipes` runtime, not compiled modules; a typical Steam + BepInEx +
Thunderstore game belongs there unless it needs behavior the closed family cannot express.
External module development is experimental at this stage; read
[`../STATUS.md`](../STATUS.md) before treating the SDK as a supported third-party surface.
An external author should start with `docs/module-sdk.md` and the minimal sample under
`samples/Re.Sample.ExternalModule/`; the SDK also exposes `ModuleConformance.Inspect`. For a
complete game-shaped example, copy `samples/Re.Sample.Game/`.
Before adding a game that does not look like Minecraft (an external store, no launcher-managed
instances, game-owned mods), read the shipped game READMEs under
`../../rook-games/games/<id>/README.md` and keep the new adapter's differences local to its module.

## One module model and dual placement

Official and third-party game modules use one authoring and integration model: declarative
commands and descriptors plus typed host-owned capabilities and operations. The same code must
pass guest-runtime registration and acceptance. Official status changes admission, trust and
placement only, never the module API surface, and in-process official execution is a host placement
adapter rather than a second module model. Privileged effects — launch/process, content deploy,
accounts/session material, HTTP and selected files — stay host-owned for both placements
([ADR 0009](adr/0009-unified-game-module-contract.md)).

Official game modules must ship a signed `sandbox.grants.json` capability declaration beside the
manifest. It declares least privilege for guest execution; it does not select placement and is not
an authority grant. Official packages are accepted with or without it; host policy
`modules.placement` (`RL_MODULE_PLACEMENT`) chooses `official-guest` (default: granted modules run
in the guest when available, ungranted modules and granted modules without a guest runtime run
in-process), `official-in-process` (fast path for official add-ons), `in-process` (compatibility
escape hatch: the guest sandbox is disabled for every admitted module) or `force-guest`
(emergency/strict: every official and third-party module must carry signed grants and run in the
guest with no in-process fallback). Third-party registry modules are not guest-only by default:
ungranted packages run in-process with the full `IModuleConfiguration` API, and signed grants opt
them into guest placement and acceptance. An explicit per-module unsandboxed grant overrides guest
placement for a granted package outside `force-guest`; protected release members stay in-process
and are not grant-eligible. Guest placement is qualified on Linux x86-64 only. Policy is
host-owned, has no module or guest toggle, and changes apply on startup or the next generation,
never per invocation.

One signed package carrying grants must be able to run in-process under `in-process`/
`official-in-process` or in the guest under policy/emergency without a different codebase.
Third-party packages without grants run in-process with the full `IModuleConfiguration` API by
default; signed grants opt them into guest placement and acceptance. New and migrated official
games must ship signed grants and pass guest acceptance; CI exercises both placements for
grants-bearing official games. In-process code remains trusted and can technically bypass API
conventions; the guest placement is the enforced boundary. Official packages without grants are
accepted in transition in-process only (not `force-guest` eligible), but do not add a new official
game without signed grants and guest acceptance. Current migration status: Sunrise, SS14, the HoYo
family (Genshin, Honkai, HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale and DRG carry grants and
guest tests. The official `accounts.hytale` and `accounts.ss14` account providers are host-trusted
components inside the single `hytale` and `ss14` game packages (`components.json`), not separate
add-ons; account providers are not a guest contribution and `force-guest` refuses/skips those
components. DRG's required `drg-codec` pak codec is a host-trusted component inside the `drg`
package (`components.json`), reached through generic contract lanes and `ExtensionOperationScope`;
`force-guest` refuses/skips that component, so DRG pak operations fail closed there while the main
guest module still loads. `drg-mint` is an independent optional package that contributes through
`drg/integration@2` without modifying DRG source; it is not a component or compile-time reference.

Package components let a game ship privileged helper assemblies inside its own signed package
without creating another module identity, registry entry or version. `components.json` declares
bounded component ids, relative assembly paths, entry types and placement; the loader verifies
them as part of the signed file list and registers host-trusted components on the parent module's
builder. Components may add plugins (contract contributions or exports) and account providers;
they cannot register games, commands or other providers. Publisher packages declaring host-trusted
components load them when the package is placed in-process (ungranted default, guest-unavailable
fallback or `in-process` policy) or holds a valid per-module unsandboxed grant; a component-bearing
package that would run in the guest is refused unless granted unsandboxed. `force-guest`
refuses/skips host-trusted components and never falls back.

The per-module unsandboxed opt-in is a dangerous exception for one profile-scoped, exact-identity
module: it exists in the CLI/API/backend/desktop UI, requires a reviewed plan hash plus
explicit confirmation, is invalidated by any update/identity change, is ignored by `force-guest`,
and never provides an automatic fallback when guest placement fails. An unsandboxed in-process
module has the launcher user's full rights; a signature is admission control, not a sandbox.

### Guest seams for game modules

Use the host-owned generic seams rather than game-specific host branches or ambient access:

- Launch requests carry optional bounded `Arguments` through `LaunchWorkflow`; pass user-provided
  game arguments there rather than constructing a process in the module.
- Account-derived launch secrets use `IAccountLaunchWorkflow.LaunchAsync(request,
  AccountLaunchMaterialRequest(accountId, capability, parameters?, placeholders?), ct)`. The module
  must declare the capability in `module.json` `capabilities`; secret material names map to distinct
  launch placeholders, the host injects `LaunchSecretMaterial` values at the process boundary,
  returns only values the provider explicitly marked `Secret: false` as visible facts, and disposes
  the lease. Direct `IAccountSessionBroker` material/token calls remain refused in guests.
- HTTP authentication for a declared external origin uses a `sandbox.grants.json` `credentials[]`
  entry with `usage: "http"`, a required `header` and secret-looking host `setting` declared in
  `module.json` `settings`, and optional printable-ASCII `prefix` (for example `"Bearer "`). The
  host resolves the value from `RL_*`/`RELIB_*` deployment configuration and injects it per
  request/redirect hop only for the matching granted origin; never read or send the secret in
  module code. `usage: "launch"` and `usage: "tool"` grants also name a declared secret-looking
  `setting` and distinct bounded `placeholder` (and known origins): launch grants inject
  `LaunchSecretMaterial` through the approved launch workflow (merged with account material),
  while tool grants substitute placeholders in `process-session.start` arguments/environment,
  censor the resolved values and validate post-substitution bounds; values stay host-side and
  `launchable.process-start` does not inject them.
- `IExternalHandoff` performs declared `store-app` and `external-uri` handoffs
  (`ExternalHandoffRequest` / `ExternalHandoffResult`). The target must match the module's signed
  `sandbox.grants.json` `launchables`; URI handoffs refuse arguments and block `file`, `http(s)`,
  `javascript`, `data`, `mailto` and local/IP targets; store-app handoffs accept optional argument
  tokens and require the executable to be absolute or host-allowlisted, regular, outside
  guest-writable roots and inside a granted read root. Guest dispatch consumes one-shot process
  consent.
- `ISelectedFileAccess` stages one user-selected host file (`StageInputAsync`) into a fresh private
  path under a module-writable root or exports one guest file (`ExportOutputAsync`) to an exact
  selected destination. Inputs/outputs map to `ParamControl.File` or `ParamControl.Directory`;
  output/write consent requires `ParamEffect.Write` or `ParamEffect.Delete` and matches exact
  normalized paths only. The CLI resolves relative `ParamControl.File`/`ParamControl.Directory`
  values to absolute paths against host cwd before dispatch; daemon-originated relative invocations
  still lack client-cwd consent and are not covered. Directory import
  staging remains `IImportStaging`.
- Supported guest contributions are game/status providers, doctor probes, content-sort, share,
  netplay, server-browser (including join), launch extensions, plugin attachments, vocabulary and
  fixed plugin exports. Large share payloads and documents use host-owned chunked blob staging
  under the unchanged 48 KiB inner request and 64 KiB host-call envelopes; guest share apply
  receives host-derived one-shot dispatch consent only for declared source prefixes and launchables
  needed by the approved apply, and preview never receives process consent. Unsupported families
  stay `accountProvider`, `storeIntegration` and `daemonHandler`.
- Module-defined contract extension points use the generic contract lane
  (`DefineExtensionPoint(ExtensionPointContractDeclaration, …)` +
  `Contribute(..., ExtensionContractContribution, …)`, consumed through
  `IExtensionContractRuntime`). Legacy CLR generic extension points are in-process only and guest
  registration rejects them with `guest.legacy-extension-point`; ContractGen schema v2 accepts
  optional `extensionPoints` declarations and generates typed provider/client adapters with payload
  validation for their named operations, while the generic lane still carries bounded opaque strict
  JSON.

## 1. Project and manifest

Create `modules/Re.Module.<Game>/Re.Module.<Game>.csproj`, target `net10.0`, and reference
`Re.Module.Sdk` plus the module's own ecosystem project. The module contract, product-command
ergonomics, account/share seams and progress/daemon contracts live in `Re.Module.Contracts`; the
full SDK package adds the host, kernel, local-path and UI implementations a game needs. Do not
reference `Re.Cli.App` or `Re.Modules`: the command surface is generated from declarations, and the
loader implementation is not module API.

Add `module.json` next to the project and copy it to the output:

```json
{
  "schemaVersion": 5,
  "packageFormat": 2,
  "kind": "game",
  "id": "terraria",
  "version": "0.1.0-pre",
  "minHostApi": 5,
  "distribution": "registry",
  "assembly": "Re.Module.Terraria.dll",
  "entry": "Re.Module.Terraria.TerrariaModule",
  "afterOptional": ["accounts"],
  "contributes": {
    "games": [
      { "id": "eco:terraria", "name": "Terraria", "storeIds": { "steam": "105600" } }
    ]
  }
}
```

`id` is the stable module identity; `assembly` is relative to the module directory; `entry` is the
`ILauncherModule` type; `after` is a required topological dependency list, and the
`afterOptional` / `requires` declarations are ordering hints that respect the dependency graph.
`kind` is `game` for a playable ecosystem and `extension` (or absent) for account providers,
tools and shared services. A `game` module must contribute one `IGameStatus` with `AddGame(...)`:
the loader refuses a `kind: "game"` manifest that contributes none, and
`ModuleConformance.Inspect(module, kind: ModuleKind.Game)` fails with `game.no-presence`. That is
what keeps a game from loading as commands no GUI lists. Schema 5 `contributes.games` is the
catalog surface: `rl module show` and the desktop
can name the game without loading the assembly, and the loader checks that the declared ids match
the `AddGame` calls exactly.
The loader refuses a manifest that escapes its directory, a mismatched entry type, a
contract-version mismatch, an unknown `kind`, or a dependency cycle, and surfaces the failure as a
startup diagnostic without taking the platform down.

Stamp the assembly so the loader can reject an incompatible contract before constructing anything:

```csharp
using Re.Module.Sdk;

[assembly: LauncherModuleContract(ModuleContract.Version)]
```

Contract version 5 is the current module contract. Before the assembly is loaded the host reads
its `Re.Module.Contracts` PE reference and refuses a different major with
`MODULE_ABI_MISMATCH`; after load it also checks the `LauncherModuleContract` stamp exactly. A
binary built against another stamp is refused before its types are constructed.

## 2. Module entry

```csharp
public sealed class TerrariaModule : ILauncherModule
{
    public string Id => "terraria";

    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("terraria", "Manage Terraria instances and worlds", 30),
    ];

    public void Configure(IModuleConfiguration builder)
    {
        var services = builder.Services;
        var store = services.Require<IStore>();
        var workspace = services.Require<KernelWorkspace>();
        var reconciliation = services.Require<ReconciliationWorkflow>();
        var launch = services.Require<LaunchWorkflow>();

        // The ecosystem plugin owns subject kinds, verbs and launch/reconcile assembly.
        builder.AddPlugin(TerrariaPlugin.Id, new TerrariaPlugin(/* ... */));

        // The product plugin owns commands and durable product use cases.
        builder.AddPlugin(TerrariaProductPlugin.Id, new TerrariaProductPlugin(/* ... */));

        // Required for kind "game": one status the overview lists and inspects once.
        builder.AddGame(new TerrariaGameStatus(/* ... */));
        // Optional: module-owned diagnostics.
        builder.AddDoctorProbe(new TerrariaStorageDoctorProbe(/* ... */));

        // Optional global contributions: the loader applies these after a successful load.
        builder.AddShareGame(new TerrariaShareGame(/* the module's own services */));
    }
}
```

`Configure` runs before the plugin host is built. Required shared services are seeded by
`Re.Cli.App` (`IStore`, `IJobs`, `KernelWorkspace`, `ReconciliationWorkflow`, `LaunchWorkflow`,
`HttpClient`, account contracts, `ModuleOptions`, and the platform seams
`TimeProvider`, `IPlatformEnvironment`, `IHostInfo`, `IProcessQuery` and `IJavaRuntimeProbe`).
Read those seams
instead of calling `System.Environment`, `Process` or `DateTime` directly: the test host replaces
them deterministically. A module may publish its own service with `services.Provide<T>` for another
module to consume; loading order is declared by `after`. The raw `ISecretVault` is deliberately not
in this registry: a plugin reaches only its scoped activation-context view, so a foreign
`SecretRef` is refused.

Games that need a local offline identity use `IOfflineIdentities` (it replaces the old
`IOfflineAccounts` seam): list, ensure, select and delete without owning a profile store. The
stable UUID is stored per consumer in `Account.Profiles`, so it survives a rename and is never
re-derived from the display name.

Deployment settings are read from `ModuleOptions.Setting("RELIB_...")`; the composition root
exposes only the launcher-owned `RELIB_*`/`RL_*` values and the loader further scopes them to the
names in `module.json`'s `settings` array. A module that needs a private service reads its own
declared variable and validates it, so adding a game does not change `ModuleOptions`.

`ModuleOptions.PromptBridge` is true when the machine surface has a real answer channel (the
daemon). Gate interactive choices on `context.CanPrompt` and this flag, not on
`ModuleOptions.MachineReadable` alone: `rl --json` without a bridge must still refuse instead of
silently taking a default, while the daemon must ask.

## 3. Start from the scaffold

```bash
rl module new Acme.Game --output ~/src
```

The generated tree has the project, `module.json`, a game-status contribution, one example product
command and `tests/Acme.Game.Tests`. The manifest is schema 5 with `packageFormat: 2`, `minHostApi: 5` and `contributes.games`, and the
command root defaults to the module id so two game scaffolds do not collide. The default test
project runs `ModuleConformance.Inspect`; `--testing-version` adds the packaged
`Re.Module.Testing` suite through load, command listing, game status and a command run, while
`--contracts-project` infers the sibling project. In this checkout:

```bash
rl module new Acme.Game --output /tmp \
  --contracts-project ./src/Re.Module.Contracts
```

An explicit `--testing-project` or `--testing-version` overrides inference. Add the full
`Re.Module.Sdk` reference when the game opens kernel sessions or renders terminal UI. The command
never overwrites an existing target. Replace the example command, keep the module identity and
contract stamp, and add acceptance tests for real install/launch behavior.

The repository keeps one complete game-shaped sample at `samples/Re.Sample.Game/`: manifest
`kind: "game"`, game status, a command that declares its typed payload, a fetch status page and its
own ASCII art, plus a `ModuleTestHost` suite. It is an in-tree sample linked by project reference,
not a standalone copy target: a copy outside this checkout will not resolve its `Re.Module.Sdk`,
`Re.Product` or `rook-core` references. External authors should start from `rl module new` and add
package references. `samples/Re.Sample.ExternalModule/` stays the minimal module for an
external author; the contracts consumer check compiles the command, account and share shape against
the `Re.Module.Contracts` package alone.

## 4. Ecosystem plugin

The ecosystem project should not reference the CLI or the host. It declares one or more
`SubjectKindDeclaration`s and the verbs it claims:

- `reconcilable` — contributes an `IReconcilable` planner and `IStorageBoundaryProvider`, so
  install/repair/plan work through the shared kernel.
- `launchable` — contributes launch assembly and a `LaunchSpec`; the kernel owns the process
  boundary.
- `presentable`, `snapshotable`, `containable` (storage boundary) — optional product verbs.
- `SourceDeclaration` — every network prefix the planner will ask for, declared before consent.

The planner returns `PlannedStep`s with declared effects, digests and a reversal. It must not write
outside the storage boundary it declares. A game that cannot express an effect as a step is not
reconcilable; it can still launch or expose a product command.

A `launchable` contribution describes the process as a `LaunchDescription`. That record carries the
executable, arguments, working area, named areas, secret references, ownership, caveat and its
`Environment` dictionary of non-secret additions (a value may name a secret entry as a placeholder;
the kernel resolves it only at the process boundary). A launch preview carries that exact
description in `LaunchPreview.Description`, and an approved launch passes the same instance to the
ecosystem's `StartAsync`, so the preview and the started process cannot diverge.

`StartAsync` must treat that approved description as authoritative: start its executable, arguments
and environment verbatim instead of re-planning. Re-planning in the start path makes a network read
part of consent and lets the started process diverge from what the person saw.

### Play-time metadata

A launchable should set `LaunchDescription.Play` to a `PlayDescriptor` naming the stable game id
(`eco:<root>`), display name, instance/profile, account and version facts it already resolved. The
platform records the session at the launch boundary; a module must not keep a second playtime
counter. `PlayTracking.Supervised` waits for exit and records its exact duration;
`PlayTracking.Detached` starts the process and leaves a pid watcher in the daemon;
`PlayTracking.External` belongs to a store that Rook does not supervise. A module without a
descriptor still gets a fallback row from its subject kind and id, but the card and history will be
less specific.

A detached launch is a durable session, not a command child. The daemon submits launches detached
by default, and `rl launch --detach` asks for the same from the CLI: the command returns once the
OS accepted the process, the main step starts through `IManagedProcessHost`, and the session is
recorded under the runtime `processes` directory. Any later process or a restarted daemon can list
it (`rl session list`), read its captured output (`rl session show`/`rl session logs`) and stop it
(`rl session stop`, which also finishes the matching play session as stopped). A launch that
declares post-exit hooks cannot detach: an explicit `--detach` is refused with
`launch.detach-hooks`, and the daemon's default detach keeps that launch supervised so the hooks
run in order. A plain `rl launch` without `--detach` is still supervised.

### Game targets and profiles

Every game contributes its local workspace through `GameStatus.Targets`. A target is one of:

- `Instance` - a separately materialized copy (Minecraft, Hytale, Sunrise);
- `Profile` - a named desired state inside one install (RimWorld profiles, DRG profiles);
- `Global` - the one live state a game owns (tModLoader's enabled set, SS14's server list).

`GameTarget` carries the stable id, name, version, content count, active/installed state,
capability tokens, and `GameTargetRules`. The rules are the compiled module's policy:

```csharp
new GameTarget(
    Id, DisplayName, profile.Name, profile.Name,
    GameTargetKind.Profile,
    GameTargetIsolation.Switched,
    profile.GameVersion, profile.ModCount, Active: false)
{
    Detail = "saved load order",
    Capabilities = [GameTargetCapabilities.Share],
    Rules = new GameTargetRules(AllowsAutoApply: false),
};
```

A game that can activate a target implements `IGameTargetSwitch`. The platform routes
`rl targets use GAME TARGET --yes` to that method; a `Global` target that has no selection rule
refuses instead of pretending it can switch. A game that can create or delete a target implements
`IGameTargetLifecycle`; `GameTargetRules.CanCreate` and `CanDelete` describe the policy, and
`rl targets create|delete` routes through the same compiled contribution. The platform owns
confirmation, naming and the neutral descriptor; the game owns what `--options` mean.

A destructive target declares `GameTargetCapabilities.Backup` and, when only part of its backup
sets belongs to the target, `CheckpointSets`. The platform's `IGameTargetCheckpoints` copies those
sets into a local checkpoint, verifies every digest, restores through the confined writer and then
asks the game's `IBackupGame` to repair metadata. `rl content install` takes the same checkpoint
before `IContentApply` when the content target declares `Backup`; a failed apply restores it.
`AllowsAutoApply` is the only permission the background timer consults; sharing additionally
requires a checkpoint for a `Switched` or `GlobalMutation` target. A game that has no
checkpoint-safe write leaves it false.

The platform registry projects legacy `Instances` into `Instance` targets when a module has not
migrated yet. New modules should publish `Targets` explicitly; `LauncherInstanceView` remains the
home-card projection, not a second target list. Sharing, content, saves and launch address the
same target ids.

### Content and save capabilities

The same `IGameStatus` contribution may implement `IContentGame`, `IContentApply` and/or
`ISaveGame`. This is how a game exposes a neutral content profile, a consented apply and its
user-owned save roots without a second registration:

```csharp
internal sealed class AcmeGameStatus(...)
    : IGameStatus, IContentGame, IContentApply, ISaveGame
{
    public string Id => "eco:acme";
    public string GameId => Id;

    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct) =>
        // installed mods/packs, versions already resolved by the game's own state
        ...;

    public Task<ContentResolution> ResolveAsync(ContentPlanRequest request, CancellationToken ct) =>
        // pure plan; the same closure the apply path will resolve
        ...;

    public Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default) =>
        // refuse before any effect without request.Confirmed/AllowDownload
        ...;

    public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct) =>
        // absolute roots + stable ids, e.g. new SaveRoot("saves", "/home/me/.../Saves")
        ...;

    public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct) => ...;
}
```

`IContentGame` is read/plan only; `IContentApply` is the one neutral mutation path and owns its
consent and effect ordering. Set `ContentApplyResult.NextCommand` when the apply has an exact
continuation; `ToCommandLine()` renders it and the legacy `Next` string remains for compatibility.
Use `ContentInstanceIds.Single` as the target id for a game with one install and no platform
instance model; use the game's own target/profile/instance id otherwise. The id must also appear in
`GameStatus.Targets`. Report apply progress
with `ContentApplyStages` (`resolve`, `download`, `write`, `verify`, `complete`) so a surface never
parses game-specific stage text. The platform commands are `rl content list|search|plan|install`
and `rl saves list|create|restore|delete`; a game may keep its own command surface over the same
service. `ISaveGame` declares roots; `SaveSnapshotWorkflow` owns capture, the shared
`platform/save-snapshot` manifest, confirmation, the safety snapshot, retention and restore
confinement.

A game may also implement `IBackupGame`. It returns one `BackupSet` per instance or profile set:
an absolute root, a stable id, and `BackupItem`s classified as `Metadata`, `LocalContent`,
`RemoteContent` (locator plus SHA-256) or `Excluded` (with a reason). The platform writes the
archive and the manifest; the game never chooses an archive path. A recipe bundles local content
and records remote artifacts, while `--mode files` copies remote bytes. A game status without the
capability is recorded as an incomplete archive with a named omission. A card owned by an external
store implements `IExternalStoreGame` instead: its omission is listed, but it does not make the
launcher's own archive incomplete.

The host also publishes `IContentReferences`, the blob tokens every durable save snapshot still
names. A game that collects unreachable content must union that set with its own instance
reachability before deleting anything; this is what keeps a restore point's bytes from being
mistaken for garbage when no running instance materializes them.

A game may also implement `IDiagnostics` on the same status object:

```csharp
internal sealed class AcmeGameStatus(...) : IGameStatus, IDiagnostics
{
    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId, CancellationToken ct) =>
        // absolute paths inside the instance, e.g. logs/latest.log or crash-reports/newest.txt
        ...;

    public Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request, CancellationToken ct) =>
        // bounded reads and stable `acme.*` cause ids; no writes, no network
        ...;
}
```

`DiagnosticsWorkflow` validates the declared paths, clamps the request and normalizes the report.
`rl diagnose --game <id> --instance <id>` is the neutral surface; `--strict` makes error findings
fail the command. The game owns the compiled rules and excerpts; the platform owns the report shape
and also evaluates installed data-only diagnostics rule packs over the same declared sources.

Set `DiagnosticSource.Root` to the absolute instance or game directory that contains each declared
path. Host rule evaluation accepts a source only when its path is strictly inside `Root` and the
source and its parent chain contain no link or reparse point; a source without a root is skipped
with a bounded warning (compiled game findings still run). A `session-output` source may omit
`Root` only when its path equals the latest verified `ILaunchSessionOutputs` file under the runtime
launch-output root. Rule packs never name files: only declared sources of text kinds (`session-log`,
`game-log`, `crash-report`, `system`, `session-output`) are read, and `config` is never evaluated by
rules. Source reads are bounded to the newest 2000 lines, 512 KiB and 2000 characters per line.

For pack filters, publish the standard instance `Facts` keys `loader` and `side` on
`LauncherInstanceView` (`side` is `client` or `server`; `loader` is a lowercase token such as
`fabric`; a game may keep its display label in `loaderSummary`). `gameVersion` comes from `LauncherInstanceView.GameVersion` (or the matching target
version), and `os`/`arch` are host-computed. A rule with a loader, side or version filter does not
match when the corresponding fact is absent: the platform fails closed and never guesses from a
display label or path.

A game may also implement `ICaptureSource` on the same status object. It declares the absolute
directories that hold screenshots or clips, the instance each directory belongs to, and the
suffixes the game writes:

```csharp
internal sealed class AcmeGameStatus(...) : IGameStatus, ICaptureSource
{
    public string GameId => Id;

    public Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request, CancellationToken ct) =>
        // e.g. new CaptureRoot("screenshots", instanceId, "/home/me/.../screenshots", [".png"])
        ...;
}
```

`CaptureRoot.InstanceId` is nullable: a null root is user-wide and `--instance global` lists only
those global roots. `CaptureWorkflow` validates the roots, scans only declared suffixes, skips
symlinks and caps both the visited files and the returned rows; it reads metadata only.
`rl captures list|open|share` is the neutral surface. `list` is newest first, `open --path` prints
the file instead of handing it to the desktop, and `share --to DIR` copies without overwriting
either the original or an existing destination. A game with no captures simply does not implement
the interface.

A game may also implement `IContentUpdate` on the same status object when it owns content it can
move. The game checks its own source and applies the mutation; the platform admits it on
`GameCapabilities.ManagesInstall` or `HasMods`, then enforces the durable per-game policy, the
local-time window and the global concurrency cap:

```csharp
internal sealed class AcmeGameStatus(...) : IGameStatus, IContentUpdate
{
    public string GameId => Id;

    public Task<ContentUpdateCheck> CheckAsync(string? instanceId, CancellationToken ct) =>
        // read-only comparison of current and available content; no durable write
        ...;

    public Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request, IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct) =>
        // the game's existing governed mutation path, not a second installer
        ...;
}
```

`rl content update list|policy|apply|run` is the neutral surface. Modes are `manual`, `on-launch`,
`always` and `high-priority`; `--window HH:mm-HH:mm` uses local time and may wrap midnight. A launch
path calls `IContentUpdateGate.PrepareLaunchAsync`; an adapter failure becomes a warning, never a failed
launch. A game that does not implement the interface — or whose install is owned by an external
store — is never updated by the platform.

Set `PlayDescriptor.NativeRichPresence: true` only when the game has its own Discord Rich Presence.
The optional Discord provider then leaves that game's own RPC in control in `auto` mode instead of
publishing a competing Rook activity. Users can override the decision per game with
`rl discord game <game-id> auto|rook|native`; game modules must not name Discord in shared platform
code.

`LaunchRequest.Identity` is a typed `LaunchIdentity(LaunchIdentityMode, Id?)`, not a raw string:
`Default` means the ecosystem selection, `Named(id)` is an explicit ecosystem identity and
`Anonymous` means no identity even when one is selected. `Offline` remains a separate flag for an
offline execution mode; a game that has no offline mode ignores it.

A command that is internal to the launcher declares `Visibility = CommandVisibility.Hidden`; it
still routes when named, but ordinary help and completion omit it. An input property marked
`[Passthrough] string[]` receives the raw tokens after `--`, which is the supported path for a
launcher handoff or another tool that owns its own argument grammar.

A refusal is not a prose string. `ApplicationLaunchResult.Refusal` is a
`LaunchRefusal(Code, Message, Next)`: a surface reads the stable code and, when present, the `Next`
command that resolves it. The result also carries `Preview` for both a dry run and an approved
launch, so a surface never calls the ecosystem a second time to render argv. Under permissive trust
an unsigned module may contribute subject kinds and launch through this workflow; signatures are
admission control, not launch authorization.

### External installs and imports

A game that can already be installed by another launcher does not hand-scan those paths. Compose
the read-only providers in `Re.GameKit.Installs` instead:

- `IExternalInstallProvider.Discover` returns neutral `ExternalInstallCandidate` evidence for one
  launcher family. `ExternalInstallDiscovery.Discover` runs the providers in order, removes duplicate
  game trees, reports every searched root and isolates one provider's failure.
- `ILauncherImportSource.Read` returns profiles or instances another launcher owns. The host
  registers what it chooses; the source launcher's files, tokens and account records stay untouched.

Providers never write, repair or launch a tree. The game module maps the neutral candidate to its
own instance record and keeps its game-specific path rules in one shared support type, not in each
provider. Hytale's official, Flatpak, HyPrism, hrs-launcher and explicit-tree discovery is the
reference composition.

### Rooted effects

A step can address a writable root outside the kernel world. `IStorageBoundaryProvider` declares
absolute `fs` roots; `ReconciliationWorkflow` opens one realm per declared root and uses the
declared opaque target as the realm id. A `StepEnvelope` selects its root with the init-only
`Root` member; `Effect.Target` stays relative to that root and opaque to the kernel. A delete is
`EffectKinds.FileDelete` (`fs.delete`), declared as a write so the same `fs` grant and seal cover
it. File writes replace an existing file; tree projections remain create-only. A step carries one
root, so a plan that needs two roots in one atomic step must split into steps.

Roots are declared by the host composition, not allowlisted by the kernel: a game declares the
directories it owns (including its own config under `~/.config/...`), and a target that escapes
its declared root is still refused with `realm.escape`.

## 5. Commands and product surface

Commands are declarative records with attributes; the handler is a thin adapter over a product
service:

```csharp
[Command("re.product/terraria.instance.create", Summary = "Create a Terraria instance",
    Examples = new[] { "rl terraria instance create World" })]
public sealed class CreateCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, CreateInput>(service, "instance.create");

public sealed record CreateInput(
    [property: Argument("name", help: "World name.")] string Name);
```

Register commands in the product plugin with `builder.AddCommand<TCommand, TInput, TResult>()`,
or let `builder.AddCommandsFromAssembly(assembly, serviceType)` register every `[Command]` type
whose constructor takes that plugin's service. The attribute remains the one route declaration;
the command root is the module's `ModuleCommandGroup`; the core must not know it. A module's
ecosystem id takes the form `eco:<root>` (for example `eco:terraria` next to the `terraria` command
group); the GUI uses that local name to join an overview game to its declared commands and its
account-binding consumer. A product command
returns `ProductCommandResult` (flat fields for `--json` and plain text), `RichProductResult`
(the same fields plus a `PresentationView` for the terminal) or `FetchProductResult` (the same
fields plus a `FetchView`, the fetch-tool status page described below). A GUI consumes the flat
fields and the `--json --help` command catalog, so keep labels stable.

On failure, return `ProductCommandResult.Refusal(code, message)` or `Failed(new ProductError(...))`
instead of only a prose field. `ProductCommandResult.Error` is a `ProductError(Code, Message,
Next, Details)`: the machine token, the diagnostic, the command that continues the workflow and
structured non-secret evidence. The CLI keeps the flat `Error`/`Error code` fields for older
scripts and an envelope carries the typed error to a GUI; the daemon maps it to a diagnostic. A
doctor probe reports the same shape: `DoctorFinding.Message` is human evidence and
`DoctorFinding.Details` is a stable `IReadOnlyDictionary<string,string>` of non-secret facts.

### The status page

`rl <game> status` draws through one core layout, the fetch page: an optional emblem beside sections
of labelled facts, then the command that moves the setup forward. A game supplies facts and
meaning, never drawing code — that is what keeps every ecosystem's status the same page and a new
game free of a renderer. Describe the page with `FetchView` and return it in a
`FetchProductResult` (or implement `IFetchPresentable` on the result record):

```csharp
var sections = new List<FetchSection>
{
    new("MyGame",
    [
        ProductPresentation.Fact(FetchIcon.Launcher, "Launcher", version),
        ProductPresentation.Fact(FetchIcon.Installed, "Installed",
            installed ? "yes" : "no",
            installed ? Emphasis.Positive : Emphasis.Negative),
    ]),
};
return new FetchProductResult(
    true, fields,
    ProductPresentation.Fetch(
        heading: $"{account} @ {instance}",
        emblem: new FetchEmblem("MyGame", "mygame"), // three letters + a stable colour seed
        sections,
        next: "rl mygame play --allow-launch"),
    payload);
```

Each fact's `FetchIcon` selects one glyph from the renderer's small shared set; the glyph and the
label carry the same colour, so a game picks a meaning rather than a codepoint. The glyphs live in
the Nerd Font private-use range: a terminal without a Nerd Font draws a placeholder, while the label
and value stay readable. `Emphasis` colours the value by meaning. A game may also pass its own logo
as ASCII art — lines of coloured runs in a `FetchArt` — the way a fetch tool draws the platform's
mark:

```csharp
var logo = new FetchArt(
[
    new FetchArtLine("  /\\  ", "#7cb342"),
    new FetchArtLine(" /  \\ ", "#7cb342"),
    new FetchArtLine("/____\\", "#689f38"),
]);
```

The art is characters and `#rgb`/`#rrggbb` colours only, so it stays surface-neutral; the surface
escapes it, colours each run, and aligns its top edge with the page heading. An official game page
must ship its own 32 by 32 logo; the generic fetch-page fallback below is not a substitute for it.
Without art the generic emblem is the ecosystem name's first three letters in block type, coloured
from `ColorSeed`. In unstyled output solid art becomes shade blocks chosen by luminance, so a logo
survives without colour; the emblem is dropped only when it would leave too little width for the
facts. Values wrap under their labels on narrow terminals. The view is never serialized: `--json`
still reads the flat fields and the typed payload.

The renderer draws each section as a title and a side-less box, pads every value to the widest label
in its section, and caps the box width so a long path wraps instead of stretching across the screen.
One long label (`tModLoader bootstrap`) pushes every value right, so prefer one or two words
(`Bootstrap`). Print paths under the home directory as `~/...`, keep counts and build ids short,
and leave sentences to the flat fields that `--json` prints — the page is a glance, the fields are
the report.

Every irreversible action is explicit: network effects need `--allow-sources`, process start needs
`--allow-launch`, destruction needs `--yes`. An interactive surface may ask for the same consent,
but `--json` and redirected input must never prompt; they fail with the exact rerun command.

Annotate the declaration so a generated surface can warn before submitting, without inventing a
game-specific dialog:

```csharp
[property: Flag("--allow-launch", help: "Actually start the game.",
    Effect = ParamEffect.Process)]
bool AllowLaunch = false,
```

`ParamEffect` is a flags enum (`Network`, `Process`, `Write`, `Delete`); `--yes` in a guided play
can be `Network | Process`. The catalog carries the effect as a lowercase string, and the desktop
form shows the selected effects. This is presentation, not enforcement: the command still refuses
without the flag.

`Requires` is different: the command adapter turns it into a Respect dependency, so an option or
flag supplied while a required sibling is absent is refused before the handler runs. Use it for a
destructive modifier that only makes sense with its confirmation flag, for example
`Requires = ["--yes"]`. It does not prove that a handler honored a standalone effect flag; that
remains the handler's contract.

Declare how a surface should route the command:

```csharp
[Command("re.product/mygame.play", Summary = "Play MyGame",
    Execution = CommandExecution.ExternalHandoff)]
```

`CommandExecution` is one of `Standard`, `ReadOnly`, `LongRunning` or `ExternalHandoff`. The
catalog exposes it as `standard`, `read-only`, `long-running` or `external-handoff`; the GUI shows
the value and can choose a result card, a streamed operation, or an external hand-off. It is
routing metadata, not authorization: a launch still needs `--allow-launch`, and a write still
needs its own consent flag.

Declare a read-only preflight command when a consent flag needs evidence before submission:

```csharp
[Command("re.product/mygame.install", Preflight = "re.product/mygame.plan",
    Execution = CommandExecution.LongRunning)]
```

The catalog carries the id as `preflight`; the generated form maps matching parameter names (then
positional arguments) into the preflight argv, shows the result, and disables the consent-bearing
submit until it succeeds. The preflight is evidence, not authorization.

Declare the typed payload a command returns, so a surface can pick its own renderer without the
core knowing any game:

```csharp
[Payload(typeof(MyGameInstanceListView))]
[Command("re.product/mygame.instance.list", Summary = "List MyGame instances")]
```

The catalog carries `typeof(MyGameInstanceListView).Name` as `payloadType`, empty when the command
returns only flat fields. The typed attribute keeps the catalog name and the payload record from
drifting; the core still never maps command ids to payload shapes, so a surface may switch on the
name in its own code or ignore it. `--json` keeps the typed payload in `payload`; the name is a
rendering hint, not a new wire contract.

## 6. Game status

Implement `IGameStatus` and register it with `builder.AddGame`:

```csharp
public sealed class TerrariaGameStatus(/* local state */) : IGameStatus
{
    public string Id => "eco:terraria";
    public string DisplayName => "Terraria";

    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        // Read local durable state only: no network, no writes.
        return new GameStatus(
            Id, DisplayName, Ready: false, Summary: "no world",
            [
                new ReadinessStep("Create a world", false,
                    "rl terraria instance create World"),
                new ReadinessStep("Install", false,
                    "rl terraria instance install world --allow-sources all"),
                new ReadinessStep("Play", false,
                    "rl terraria instance launch world --allow-launch"),
            ],
            Next: "rl terraria instance launch world --allow-launch")
        {
            Instances =
            [
                new LauncherInstanceView(
                    "world", "World", Id, "1.4.4",
                    Selected: true, Installed: true, PendingInstall: false, AccountId: null)
                {
                    Facts = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["loader"] = "tModLoader 2026.1",
                        ["branch"] = "stable",
                    },
                },
            ],
            SelectedInstanceId = "world",
            InstallState = LauncherGameInstallState.Installed,
            InstallDetail = "Steam app 105600",
        };
    }
}
```

`rl status` aggregates every game status and prints the first undone step with a command. This is
what makes a new game discoverable without changing the core or its help text. `rl overview` reads
the same contribution, and the GUI decodes it as `LauncherGameView`; one local inspection feeds the
terminal and the home screen, so they cannot disagree or ask the game twice. Never return an
instance or an account binding the game does not actually own.

### Static and dynamic contributions

`builder.AddGame` is the static path: a game module names one `IGameStatus` at registration, and the
composition seeds it into the `IGameStatusRegistry` after the module set loads. Conformance still
requires it for `kind: "game"`, and the module keeps working unchanged.

A module whose cards come from an external library registers an `IGameStatusProvider` instead:

```csharp
public sealed class SteamCards(SteamDiscoveryOptions options) : IGameStatusProvider
{
    public async Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
        => (await DiscoverAsync(options, ct))
            .Select(app => (IGameStatus)new SteamGameStatus(app))
            .ToArray();
}

public void Configure(IModuleConfiguration builder)
{
    builder.Services.Require<IGameStatusRegistry>()
        .AddProvider(new SteamCards(options));
}
```

The registry re-queries every provider on each `rl status` / `rl overview` read, flattens static
contributions first and provider results after them in registration order, keeps the first card per
ordinal id, queries providers concurrently, and skips a provider that throws instead of hiding the
cards other sources own. A provider re-reads its own source, so an app installed or a recipe removed
at runtime changes the next read without a module reload. `Remove(id)` drops a static contribution;
`RemoveProvider(provider)` drops a dynamic one. A surface still needs a new read to observe the
change: the wire carries no push notification.

A game with a server list registers an `IServerBrowser` in the seeded
`ServerBrowserRegistry` during `Configure`; the platform command `rl servers` aggregates every
registered browser into the neutral `LauncherServerBrowserList` payload. The browser is read-only
and must not install or launch anything. The game id must be the same `IGameStatus.Id`. A browser
that can map a saved server to a launch route also implements `IServerBrowserJoin`; the platform
asks it for a typed `LauncherServerJoin`, and the browser still never starts a process itself.

A supervised launch records bounded output through `ILaunchSessionOutputs`; diagnostics can declare
a `DiagnosticSourceKinds.SessionOutput` source for the latest session log instead of copying output
into game-specific files.

A game that has a selected subject but no instance model publishes
`GameStatus.SelectedSubject = new GameSubjectRef(kind, id, displayName)`; a server browser is the
canonical case. `GameStatus.Facts` carries the remaining game-owned, non-instance display facts
(account, engine, auth state) as stable string keys. A surface renders known keys and ignores the
rest. Do not fake an instance to carry either.

Instance rows are deliberately game-neutral. `LauncherInstanceView` carries the identity and state
fields plus a `Facts` dictionary keyed by stable tokens such as `loader`, `java`, `memory` or
`branch`. A game publishes only the facts it owns; a surface renders the keys it knows and ignores
the rest, and never parses a fact to make a launch decision. There is no Minecraft-shaped instance
record every game has to imitate.

Declare what the module actually contributes; the GUI never infers it from an empty list:

```csharp
return new GameStatus(Id, DisplayName, ready, summary, steps, next)
{
    Capabilities = new GameCapabilities
    {
        ContributesInstances = false, // game-owned instances, reached through commands
        UsesAccounts = false,         // Steam owns identity
        HasMods = true,
        ManagesInstall = false,       // external store owns download and update
        CanLaunch = true,             // launch may hand off to an external store
        SupervisesProcess = false,    // the external store owns the process
        ExternalStores = ["steam"],   // stores that own a copy of this title
        RequiresCurrentVersion = true,// server rejects a mismatched client
    },
    InstallState = LauncherGameInstallState.Installed,
    InstallDetail = "tModLoader",
    InstallEvidence = new LauncherGameInstallEvidence(
        "steam-appmanifest", BuildId: "12345678", UpdatedAt: timestamp),
    Image = new ImageRef(ImageRole.Emblem, path),
};
```

`RequiresCurrentVersion` is a local fact, not a network probe: the overview shows that the game
will not join on another version, and the launch path asks `IGameUpdateGate` before starting the
process. A game that never enforces a server version leaves it false.

The install-state vocabulary is `unknown`, `unavailable`, `not-installed`, `queued`, `installing`,
`update-pending`, `installed`, and `files-corrupt`. A game must use the state it can prove: an
external request that was merely accepted is not `installed`, and a missing client is
`unavailable`, not a missing game. Install evidence is local manifest data, not progress or proof
of ownership. A game that genuinely has no instance model returns an empty `Instances` list and
sets `ContributesInstances = false`; forgetting the capabilities defaults to none, so a surface
never invents a fake instance list or an account chooser. A game with local art may set `Image` to
an `ImageRef(ImageRole.Emblem, path)`; the source is a local path, the surface may ignore it or
draw it, and a missing or unreadable file must degrade to the surface's normal placeholder.

## 7. Shared profiles

A game becomes exportable by implementing `IShareGame` from `Re.Product.Sharing` and adding it in
`Configure`:

```csharp
builder.AddShareGame(new AcmeShareGame(/* module services */));
```

The loader collects the adapter and applies it to the seeded registry only after the whole load
succeeds. `module install`/`update` can therefore validate a package in the running process without
mutating the live share or account registries; the loader reports a duplicate game id instead of
letting the later declaration win.

The adapter reads local targets, captures one into a game payload plus optional attachments, previews
an import without writing, applies one generation through the game's existing installer, and
fingerprints its managed state so local edits are detected before an automatic update. The same
object also implements `IShareGamePayloadContract`: `Normalized` declares that shared content
references and install hints are portable across sources, while `GameOwned` declares a game-owned
payload that the platform validates but does not reinterpret. The core's
`sharing` extension owns the code format, revisions, blob custody, durable follow records, feeds and
the `rl share` surface; the game module never names a terminal or the sharing manager.

Reuse the game's existing install path. A generation that can be created atomically should be a new
local instance/profile, so the previous target remains the rollback. For a first import, return a
`SharePreview.Stage` recipe naming the target kind, display name and game-owned options; the
platform creates it through `IGameTargetLifecycle`, passes its id to `ApplyAsync`, and deletes it if
the adapter refuses. Existing targets use the platform checkpoint instead. Never put sessions,
tokens or machine paths in the payload, and confine every attachment path under the adapter's own
target root.
See [`sharing.md`](sharing.md) for the contract and the consent rules.

## 8. Build, publish, tests

- Add the project to `rook.slnx`.
- `gate.sh` discovers `modules/*/module.json` for publishing; a new module does not require editing
  the gate. The publish smoke asserts the core modules only; a full acceptance journey should be
  added under `tests/`.
- Add the module's tests to the solution and the gate's test set.
- Prove the journey with `Re.Testing` or a dedicated acceptance fixture: a fresh store, create an
  instance, plan/install with canned bytes, launch the stub process, and inspect the journal.
- Modules are admitted by manifest trust and placed by host policy. Every game module — official
  and third-party — uses the same authoring and `IModuleConfiguration` API; ungranted third-party
  modules run in-process by default and guest-runtime acceptance is required when a module opts
  into guest placement with signed grants. Official status changes admission, trust and placement
  only, never the module API surface. `modules.placement` (`RL_MODULE_PLACEMENT`) selects `official-guest`
  (default: granted modules -> guest when available; ungranted modules and granted modules without
  a guest runtime -> in-process), `official-in-process` (official add-ons -> trusted in-process,
  third-party modules keep the grant/no-grant ladder), `in-process` (guest sandbox disabled for
  every admitted module) or `force-guest` (all official and third-party modules must carry signed
  grants and run guest; missing grants, missing guest runtime and unsandboxed grants are refused
  with no in-process fallback). Third-party registry modules are not guest-only by default:
  ungranted packages run in-process with the full `IModuleConfiguration` API, and signed grants
  opt them into guest placement and acceptance. `sandbox.grants.json` is a signed capability
  declaration for guest execution, not a module-selected mode and not an authority grant; official
  and third-party packages are accepted with or without it. A grants-bearing module runs in the
  guest only when placement policy selects the guest and its controls and per-profile approval are
  present; protected release members stay in-process and are not grant-eligible.
  On platforms without a guest runtime, granted and ungranted modules resolve in-process under the
  non-strict policies, while `force-guest` refuses grants-bearing modules with no in-process
  fallback. Official packages without
  grants are accepted in transition in-process only (not force-guest eligible); all new/migrated
  official games must ship signed grants and pass guest acceptance, and CI exercises both
  placements for grants-bearing official games. Sunrise, SS14, the HoYo family (Genshin, Honkai,
  HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale and DRG are guest-migrated. DRG's required
  `drg-codec` pak codec is a host-trusted component inside the single `drg` package
  (`components.json`), invoked through generic contract lanes and `ExtensionOperationScope`;
  `force-guest` refuses/skips it, so DRG pak operations fail closed there while the main guest
  module still loads. `drg-mint` is a separate optional package contributing through
  `drg/integration@2`; it is not a component of `drg`. The official `accounts.hytale` and
  `accounts.ss14` account providers are host-trusted components inside the single `hytale` and
  `ss14` game packages (`components.json`), not separate add-ons. In-process official code
  remains trusted and can technically bypass API conventions; the guest placement is the enforced
  boundary. Digest and ECDSA signature verification exist, and a
  pinned deployment refuses unsigned packages; signatures are admission control, not a sandbox.
  Under permissive trust an unsigned approved module can still load, contribute subject kinds and
  launch through the consented workflow. A running daemon hot-unloads a module generation; a
  one-shot process exits. Permissions are advisory metadata, not enforcement.
- `Re.Steam` and Steam install-state tokens are available for external-store games. They read the
  client's manifests and launch requests; they never download a game or own its process.

## 9. Definition of done

A new game is done when a person who has never seen it can run `rl status`, follow the printed next
command, and reach a launched game without reading this document; when `rl <game> --help` names the
commands; when `--json` returns the same facts; when a crash leaves a typed recovery outcome; when
removing the module removes every command and ecosystem it owned, leaving the platform usable; and,
for an official game, when it ships signed `sandbox.grants.json` grants, uses the generic
guest seams where needed (`IExternalHandoff`, `ISelectedFileAccess`, launch `Arguments`,
supported contributions, contract extension points), passes guest-runtime acceptance, and CI
exercises both its in-process and guest placements. Guest-migrated official games with persistent
setup roots (RimWorld, Terraria, Minecraft, Hytale, the HoYo family, DRG) must declare explicit root
settings (`RL_RIMWORLD_DIR`, `RL_RIMWORLD_CONFIG`, `RL_TERRARIA_DATA`, `RL_PRISM_INSTANCES`,
`RL_HYTALE_ROOT`, `RL_HYTALE_GAME_DIR`, `RL_HYTALE_USER_DATA`, `RL_GENSHIN_DIR`, `RL_HONKAI_DIR`,
`RL_HSR_DIR`, `RL_ZZZ_DIR`, `RL_HOYOPLAY_DIR`, `RL_DRG_DIR`, `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`)
rather than relying on ambient home discovery.
