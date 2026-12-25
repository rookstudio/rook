Status: current · Owner: rook · Read next: [module-sdk.md](module-sdk.md)

# Add a game module

The base artifact has no game module. A game is a startup module under `modules/`: one project, one
manifest, one `ILauncherModule`. Core discovers `modules/<id>/module.json` and never references the
project. Game modules publish separately and install into `$XDG_DATA_HOME/rook/user-modules`,
surviving launcher upgrades.

Compiled examples: Minecraft (managed ecosystem), Sunrise (direct download), Terraria (Steam-only),
RimWorld (store-less, game-owned mods), SS14 (server-driven), DRG (Steam + external mod loader),
Hytale (offline-first), HoYo family (four descriptor-driven external-launcher titles in one `hoyo`
module). Valheim/R.E.P.O. are curated `recipes` data packs; a typical Steam +
BepInEx + Thunderstore game belongs there unless it needs behavior the closed family cannot express.
External authors start with [`module-sdk.md`](module-sdk.md), `samples/Re.Sample.ExternalModule/`,
`samples/Re.Sample.Game/` and `ModuleConformance.Inspect`; read shipping game READMEs under
`../../rook-games/games/<id>/README.md` for different shapes.

## One model and dual placement

Official and third-party modules share one model: declarative commands/descriptors plus typed
host-owned capabilities; the same code must pass guest registration/acceptance. Official status
changes admission, trust and placement only; in-process official execution is a placement adapter,
not a second model. Privileged effects (launch/process, content deploy, accounts/session material,
HTTP, selected files) stay host-owned ([ADR 0009](adr/0009-unified-game-module-contract.md)).
Placement policy, grants, components, unsandboxed opt-in and guest seams are owned by
[`security.md`](security.md) and [`module-sdk.md`](module-sdk.md): `official-guest` (default),
`official-in-process`, `in-process`, `force-guest`; ungranted third-party modules run in-process;
signed `sandbox.grants.json` opts into guest; protected release members stay in-process; guest is
Linux x86-64 only; policy changes apply on startup/next generation. New/migrated official games
ship signed grants and pass guest acceptance; CI covers both placements. Guest-migrated: Sunrise,
SS14, HoYo family, RimWorld, Terraria, Minecraft, Hytale, DRG. Official packages without grants are
transition in-process only, not `force-guest` eligible.

Privileged helpers ship in `components.json` package components (bounded ids, safe relative
assembly paths, entry types, placement) covered by v6. Components may add plugins (contract
contributions/exports) and account providers, not games/commands/other providers. A component
package placed in the guest is refused unless granted unsandboxed; `force-guest` refuses/skips
host-trusted components (`drg-codec`, `accounts.hytale`, `accounts.ss14`); `drg-mint` is a separate
optional `drg/integration@2` package.

### Guest seams for game modules

Use generic host-owned seams (details in [`security.md`](security.md) and [`module-sdk.md`](module-sdk.md)):
bounded launch `Arguments` through `LaunchWorkflow`; `IAccountLaunchWorkflow` for account-derived
placeholders with manifest-declared capability and one-shot consent; `usage: http` header
credential grants injected per hop; `usage: launch`/`tool` placeholder grants; `IExternalHandoff`
for declared `store-app`/`external-uri` launchables; `ISelectedFileAccess` for exact selected file
stage/export (`ParamControl.File|Directory`, write requires `ParamEffect.Write|Delete`); directory
staging via `IImportStaging`; contract extension points via the generic lane (`guest.legacy-
extension-point` for legacy CLR). Supported guest contributions: game/status, doctor probes,
content-sort, share, netplay, server-browser (+join), launch extensions, attachments, vocabulary,
fixed exports, contract points. Unsupported: `accountProvider`, `storeIntegration`, `daemonHandler`.
Large share payloads use host chunked blob staging; share apply gets one-shot consent only for
declared prefixes/launchables; preview gets none. Never build a process or read ambient host paths
in the module.

## 1. Project and manifest

Create `modules/Re.Module.<Game>/Re.Module.<Game>.csproj`, target `net10.0`, reference
`Re.Module.Sdk` plus the ecosystem project. Do not reference host/CLI implementation assemblies.
Manifest: exact schema 5, package format 2, signature v6, `kind: "game"`, `distribution: "registry"`,
`minHostApi: 5`, and `contributes.games` entries with `eco:<id>` matching `GameStatus.Id` and each
game's owned roots in `roots`. A module normally contributes one game; a descriptor-driven family
may contribute several games (e.g. `hoyo` declares four `contributes.games` entries with roots
`genshin`, `honkai`, `hsr`, `zzz` plus shared root `library` in `contributes.commandRoots`).
Unrelated shared roots belong in `contributes.commandRoots`; never declare a root in both.
Fields/v6 binding: [`module-schema.md`](module-schema.md).

```json
{ "schemaVersion": 5, "packageFormat": 2, "id": "acme.game", "version": "0.1.0-pre",
  "assembly": "Re.Module.Acme.dll", "entry": "Re.Module.Acme.AcmeModule", "minHostApi": 5,
  "kind": "game", "distribution": "registry",
  "contributes": { "games": [{ "id": "eco:acme", "name": "Acme", "roots": ["acme"] }] } }
```

## 2. Module entry

Implement `ILauncherModule` (unique `Id`, command `Groups`, `Configure(IModuleConfiguration)`,
`DeactivateAsync`), stamp the assembly `[assembly: LauncherModuleContract(ModuleContract.Version)]`,
and register a game status + product plugin per contributed game/root (plus probes/providers as
needed; a shared family reuses one module and assembly across its games):

```csharp
public sealed class AcmeModule : ILauncherModule
{
    public string Id => "acme.game";
    public IReadOnlyList<ModuleCommandGroup> Groups => [new("acme", "Acme", "Acme game")];
    public void Configure(IModuleConfiguration b)
    {
        b.AddGame(new AcmeGameStatus(...), AcmeProductPlugin.Id);
        b.AddPlugin<AcmeProductPlugin>(AcmeProductPlugin.Id);
    }
    public ValueTask DeactivateAsync(CancellationToken ct) => ValueTask.CompletedTask;
}
```

A game must call `AddGame` (`game.no-presence`). Owner-scoped `AddGame` hides while that plugin is
disabled and restores on re-enable; no owner stays generation-scoped. Duplicate ids, undeclared
owners/attachments are reported without mutating live composition. `Configure` only registers
declarations; no I/O or launch.

## 3. Scaffold

`rl module new Acme.Game --output ~/src` writes project, manifest, module class, README, `AGENTS.md`
and tests; ships without `sandbox.grants.json` (in-process by default). Then `cd ~/src/Acme.Game`,
`rl module check . --tests --load`, `rl module pack . --key publisher.pem`,
`rl module install ./artifacts/modules/acme-game-1.0.0.tar.gz`. Add signed grants only for guest
placement/acceptance. `--contracts-project` infers `Re.Module.Testing`; explicit
`--testing-project`/`--testing-version` wins. Source CLI uses project refs; installed release uses
`sdk-feed/` beside the launcher.

## 4. Ecosystem plugin

An ecosystem plugin contributes product declarations for its root: `reconcilable` (`IReconcilable`
planner + `IStorageBoundaryProvider`), `launchable` (launch assembly + `LaunchSpec`; kernel owns the
process), optional `presentable`/`snapshotable`/`containable`. `SourceDeclaration` declares every
network prefix before consent; the planner cannot invent a source later. Use `ProductCommand`
helpers and typed payloads; never reference GUI or core command types.

### Play-time metadata

Set `LaunchDescription.Play` to a `PlayDescriptor` naming stable `eco:<root>` game id, display name,
instance/profile, account and version facts. Platform records sessions at the launch boundary;
modules keep no second counter. `PlayTracking.Supervised` waits for exit and records duration;
`Detached` leaves a pid watcher in the daemon; `External` belongs to a store Rook does not supervise.
A module without descriptor gets a fallback row from subject kind/id, less specific.

A detached launch is durable: daemon submits launches detached by default and `rl launch --detach`
asks the CLI for the same. The command returns once the OS accepts the process; `IManagedProcessHost`
starts the main step and records the session under runtime `processes`. Later processes or a
restarted daemon list it (`rl session list`), read output (`rl session show|logs`) and stop it
(`rl session stop`, finishing play session as stopped). A launch declaring post-exit hooks cannot
detach (`launch.detach-hooks`); daemon default keeps it supervised so hooks run in order. Plain
`rl launch` without `--detach` is supervised.

### Game targets and profiles

`GameStatus.Targets` is the canonical workspace list: `Instance` (materialized copy, e.g.
Minecraft/Hytale/Sunrise), `Profile` (named desired state inside one install, e.g. RimWorld/DRG) or
`Global` (one live state, e.g. tModLoader enabled set/SS14 server list). `GameTarget` carries stable
id, name, version, content count, active/installed state, capability tokens and `GameTargetRules`.

Set `GameCapabilities.Workspace` on the card, including before the first target exists.
`GameWorkspaceLayout` describes presentation, not permissions:

- `HomeTitle` names the shelf and `TargetKind` selects the preferred targets and creation kind.
  An install remains visible until the first matching profile exists.
- `Pages` orders `Targets`, `Content`, `Extensions` and `Advanced`. The first available page
  opens by default. Content expands the selected profile's categories, extensions expand
  [game tabs](module-surfaces.md). The host appends omitted slots and ignores duplicates.
- `Shelf` and `Catalog` independently choose tiles or compact rows. `Emblem` chooses the
  fallback artwork. `Groupings` and `SubtitleKeys` use display facts or `$version` / `$detail`.
  The same subtitle follows the selection into Play.
- `CreateFields` supplements the name. Use `Choices` for stored ids with readable labels,
  `SeedKey` for initial values and `WhenSet` to depend on an earlier field. An empty optional
  choice omits that option. Validate the entire request again in the game module.
- Set `Import` to advertise a local archive picker and drop target. Declare the dotted extensions,
  a short format label and whether the importer needs downloads. Import into a new named target;
  validate the archive, reject collisions and never treat ordinary creation options as file grants.
- Offer `Rename` and `Duplicate` on individual editable targets. `GameTargetCreateRequest.Source`
  identifies the original target and action. Preserve its id on rename; a copy must be independent
  and have a new id. Advertise `CanDelete` only when removal is safe. Built-in launch modes
  belong in the picker, not the editable shelf.
- For store discovery, order the game after the optional store provider. A read-only `library`
  grant named `<store>-root` can use its `LibraryContentRoots` when no explicit root is set.
  The resolved directories participate in consent; do not request the entire client directory.

For example, an isolated game can open grouped instances with `version` and loader choices;
a shared install can open mods first, with compact profiles and only a name to enter.
Opening a profile is not activation. Use target rules for switching and only advertise
launch for runnable targets. Modules without a layout keep the default workspace.

For the installed list, publish exact entry ids in `Dependencies` and `Conflicts`. Mark
managed entries with `Facts["editable"] = "false"` and validate the whole selection in
`IContentEdit`. A `ContentBadge` on a catalog package or installed entry explains a
classification; use the same label for items that belong in one filter. A badge grants
no permissions. Set `OrderDescription` to explain what reordering changes and which
constraints the loader still enforces. Do not offer order editing for a cosmetic sort.
When changes to the active profile still need to be written to the game, set
`RequiresDeployment` and implement `IContentDeployment`. The player can review and
apply those changes separately. Never request deployment for an inactive profile.

The desktop sends all chosen catalog items as one `ContentPlanRequest`. Resolve them together
with existing roots and pinned versions. Give shared dependencies stable ids, report conflicts
against the affected selection when known, and refuse a broken set before writing. A compatibility
check may also try a smaller selection. Only the player's install action can apply it.

For desktop **Play**, publish `launch.kind` in `GameTarget.Facts` with the exact subject kind
registered for `ILaunchable` and its `IStorageBoundaryProvider`. When the runner needs a different
id (for example a game and profile pair), also publish `launch.subject`; otherwise the target id
is used. A target without a route cannot start implicitly. Never put a command line in either fact.

```csharp
new GameTarget(Id, DisplayName, profile.Name, profile.Name,
    GameTargetKind.Profile, GameTargetIsolation.Switched,
    profile.GameVersion, profile.ModCount, Active: false)
{ Detail = "saved load order", Capabilities = [GameTargetCapabilities.Share],
  Rules = new GameTargetRules(AllowsAutoApply: false) };
```

`IGameTargetSwitch` routes `rl targets use GAME TARGET --yes`; a `Global` target without a switch
rule refuses. `IGameTargetLifecycle` routes `rl targets create|delete`; `CanCreate`/`CanDelete`
describe policy and the game owns `--options`. A destructive target declares `Backup` (and
`CheckpointSets` when partial): `IGameTargetCheckpoints` copies sets, verifies digests, restores
through the confined writer and asks `IBackupGame` to repair metadata. `rl content install` takes
the same checkpoint before `IContentApply` when the target declares `Backup`; failed apply restores
it. `AllowsAutoApply` is the only permission the background timer consults; sharing also needs a
checkpoint for `Switched`/`GlobalMutation` targets. Legacy `Instances` project to `Instance` targets;
new modules publish `Targets`. Sharing, content, saves and launch share target ids.

### Content, save and other capabilities

Optional interfaces on the same `IGameStatus`: `IContentGame`, `IContentApply`, `IContentEdit`,
`IGameUpdate`, `IGameVerify`, `IGameUpdateGate`, `IGameVersions`, `IGameLaunchGate`,
`IContentUpdate`, `ISaveGame`, `IBackupGame`, `IDiagnostics`, `ICaptureSource`, `INetplayGame`.
Each is discovered by type; contracts, commands, consent/checkpoint rules and neutral CLI surfaces
(`rl content`, `rl game`, `rl saves`, `rl backup`, `rl diagnose`, `rl captures`, `rl content update`,
`rl party`) are documented in [`module-sdk.md`](module-sdk.md). Reuse the game's existing governed
installer; never duplicate the platform's journal, backups or save/snapshot manifests.

### External installs, imports and rooted effects

- `IExternalInstallProvider.Discover` returns neutral `ExternalInstallCandidate` evidence for one external store/launcher, not a game branch.
- `ILauncherImportSource.Read` returns profiles/instances another launcher owns; host owns consent, staging and neutral import flow.
- External-store games never download the game or own its process; hand off through declared `store-app` targets and read install state from manifests.
- Kernel-mediated effects use declared realms/roots and capabilities; never assume ambient home paths. Guests receive only declared grants; use `ISelectedFileAccess`, `IImportStaging` and the approved launch path. Module-owned effects are outside journal/recovery.

## 5. Commands and product surface

Commands are declarative attributes; handler is a thin adapter over a product service:

```csharp
[Command("re.product/terraria.instance.create", Summary = "Create a Terraria instance",
    Examples = new[] { "rl terraria instance create World" })]
public sealed class CreateCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, CreateInput>(service, "instance.create");

public sealed record CreateInput(
    [property: Argument("name", help: "World name.")] string Name);
```

Register with `builder.AddCommand<TCommand, TInput, TResult>()` or
`AddCommandsFromAssembly(assembly, serviceType)`. The attribute is the single route declaration;
root is the module's `ModuleCommandGroup`; core never knows it. Ecosystem id is `eco:<root>` (e.g.
`eco:terraria` beside root `terraria`); GUI joins game cards to commands/account consumer by that
name. Results: `ProductCommandResult` (flat fields), `RichProductResult` (+ `PresentationView`),
`FetchProductResult` (+ `FetchView` status page). Keep labels stable; GUI consumes flat fields and
`--json --help` catalog.

On failure return `ProductCommandResult.Refusal(code, message)` or `Failed(new ProductError(Code,
Message, Next, Details))`; never prose-only. CLI keeps `Error`/`Error code` fields and an envelope
for GUIs; daemon maps to diagnostics. Doctor findings carry `Message` + non-secret `Details`.

### The status page

`rl <game> status` uses one core fetch layout: optional emblem beside labelled fact sections, then
the next setup command. Games supply facts/meaning, never drawing code; return `FetchView` in
`FetchProductResult` (or implement `IFetchPresentable`). Layout handles wrapping, narrow terminals,
colour, fallback and progress; modules must not emit terminal markup.

## 6. Game status

Implement `IGameStatus` from `Re.Product`: stable `Id` (`eco:<root>`), display name, setup steps,
install state/evidence, capabilities, account selection and all owned targets from one local read.
Return honest states (`not installed`, `unavailable`, `broken`); never fabricate progress or launch
availability. `InspectAsync` is read-only, cancellation-aware and bounded; a broken game is an
unavailable card, not a failed overview. `GameStatus` projects to `LauncherGameView` (CLI) and
`GameCard` (desktop); `Image`/`Branding`/`SelectedIdentity`/`NextCommand` are in
[`module-sdk.md`](module-sdk.md). Keep canonical spelling in `DisplayName`. One status per game;
other capabilities are interfaces on the same object. Static declarations come from validated
manifest metadata + `Configure`; dynamic state is read at invocation. Never return a command the
manifest does not declare. `SelectedAccountId` remains for account-only consumers.

## 7. Shared profiles

Implement `IShareGame` from `Re.Product.Sharing`, register via
`builder.AddShareGame(new AcmeShareGame(/* services */));`. Loader applies adapters after a full
successful load; duplicate game ids are reported, not overridden. Adapter lists local targets,
captures payload + attachments, previews imports without writes, applies one generation through the
existing installer, and fingerprints managed state for local edits. Also implement
`IShareGamePayloadContract` (`Normalized` declares portable refs/hints; `GameOwned` declares opaque
validated payload). Sharing extension owns code format, revisions, blobs, follows, feeds and
`rl share`; game never names a terminal or sharing manager. Reuse the existing install path; atomic
generations should be a new instance/profile (previous target is rollback). First import returns
`SharePreview.Stage` naming target kind/display/options; platform creates via
`IGameTargetLifecycle`, passes id to `ApplyAsync`, deletes on refusal. Existing targets use the
platform checkpoint. Never put sessions/tokens/machine paths in payloads; confine attachment paths
under the target root. See [`sharing.md`](sharing.md).

## 8. Build, publish, tests

- Add project to `rook.slnx`; `gate.sh` discovers `modules/*/module.json` for publishing (no gate edit). Publish smoke asserts core modules only; add full acceptance under `tests/`.
- Add tests to solution + gate test set; prove the journey with `Re.Testing` or a dedicated fixture: fresh store, create instance, plan/install with canned bytes, launch stub process, inspect journal.
- Admission/placement follow manifest trust + host policy ([`security.md`](security.md)); conformance/guest acceptance cover shape and grants.
- `Re.Steam` and Steam install-state tokens support external-store games (read manifests, request launches); they never download a game or own its process.

## 9. Definition of done

A person who has never seen the game can run `rl status`, follow the printed next command and launch
without reading this document; `rl <game> --help` names the commands; `--json` returns the same facts;
a crash leaves a typed recovery outcome; removing the module removes all its commands/ecosystem and
leaves the platform usable. Official games ship signed `sandbox.grants.json`, use generic guest seams
where needed, pass guest-runtime acceptance and CI covering both placements. Guest-migrated games
with persistent setup roots (RimWorld, Terraria, Minecraft, Hytale, HoYo family, DRG) declare
explicit root settings (`RL_RIMWORLD_DIR`, `RL_RIMWORLD_CONFIG`, `RL_TERRARIA_DATA`,
`RL_PRISM_INSTANCES`, `RL_HYTALE_ROOT`, `RL_HYTALE_GAME_DIR`, `RL_HYTALE_USER_DATA`,
`RL_GENSHIN_DIR`, `RL_HONKAI_DIR`, `RL_HSR_DIR`, `RL_ZZZ_DIR`, `RL_HOYOPLAY_DIR`, `RL_DRG_DIR`,
`RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`) rather than ambient home discovery.
