Status: current · Owner: rook · Read next: [game-module.md](game-module.md), [guest protocol](sandbox-protocol.md)

# External module SDK

`Re.Module.Contracts` owns the module entry contract (`ILauncherModule`, `IModuleConfiguration`,
`ModuleCommandGroup`, `ModuleServices`, `ModuleOptions`, `ModuleContract`, assembly stamp),
conformance, product-command declarations, account/share seams and progress/daemon-submit contracts.
It bundles only `Re.Abi`, `Re.Contracts.Commands`, `Re.Contracts.Games`, `Re.Vocab.Core` and
`Re.Kernel.Contracts` (only logging abstraction dependency). `Re.Module.Sdk` is the thin authoring
package (entry contract + manifest schema) with no host/kernel/application/accounts/product/platform/
UI/GameKit/DB/native dependency; runtime/workflows/test harness live in launcher and
`Re.Module.Testing`; Steam toolkit stays in `rook-modules/libs/Re.Steam`.

This is a **compile/shape boundary, not a sandbox**. Manifest `execution` accepts only `in-process`;
`ModuleExecution.Isolated`, `RL_MODULE_WORKER` and self-hosted worker were removed at contract 5.
Placement is host policy `modules.placement` (`RL_MODULE_PLACEMENT`): `official-guest` (default),
`official-in-process`, `in-process`, `force-guest`; protected release members stay in-process; guest
is Linux x86-64 only with no in-process fallback. Full ladder, grants, unsandboxed opt-in and
fail-closed rules: [`security.md`](security.md).

All game modules use one model/API; official status changes admission, trust and placement only
([ADR 0009](adr/0009-unified-game-module-contract.md)). Ungranted third-party modules run
in-process by default; signed `sandbox.grants.json` opts into guest placement/acceptance and is a
least-privilege declaration, not a mode/authority grant. Official packages without grants are
transition in-process only, not `force-guest` eligible; new/migrated official games ship grants and
pass guest acceptance; CI covers both placements. In-process code is trusted and can bypass API
conventions; guest is the enforced boundary. Signed manifests, canonical v6 descriptor, package
format 2, release inventory and add-on snapshot decide admitted bytes, not in-process sandboxing.

## Status and quick start

External module development is **supported** through the same contract/SDK/test host/scaffold/
packaging workflow as official modules; guest placement is optional and Linux x86-64 qualified
([`../STATUS.md`](../STATUS.md)).

```bash
rl module new Acme.Game --output ~/src                 # game module
rl module new Acme.Plugin --output ~/src --template extension
cd ~/src/Acme.Game
rl module check . --tests --load
rl module pack . --key publisher.pem
rl module install ./artifacts/modules/acme-game-1.0.0.tar.gz
```

Generated modules ship without `sandbox.grants.json`; under `official-guest` they run in-process
with full API. Same API for official/third-party: in-process and guest both allow `AddPlugin`,
`AddGame`, `AddDoctorProbe`, `AddContentSortProvider`, `AddLaunchExtension`, `AddShareGame` and
contract extension points; guest refuses `AddAccountProvider`, `AddStoreIntegration`,
`AddDaemonHandler` and legacy CLR `DefineExtensionPoint<T>`/`Contribute<T>`
(`guest.legacy-extension-point`). Add signed grants + guest acceptance to opt in; keep default
policy or set `force-guest`; disable the sandbox globally with `modules.placement=in-process`.
Desktop Modules exposes reviewed per-module unsandboxed grants/revocations. See [module
sandbox](module-sandbox.md) and `samples/Re.Sample.ExternalModule`.

## Contract version and admission

`ModuleContract.Version` is **5**: one `IGameStatus` per game, game-neutral `LauncherInstanceView`,
typed launch refusals, seeded platform services and declarative `contributes` (`games`,
`commandRoots`). Any other stamp is refused; rebuild against Contracts `0.1.0-pre` (assembly
`5.0.0.0`). Admission happens twice: before load PE metadata must reference
`Re.Module.Contracts` major 5 (`MODULE_ABI_MISMATCH`/`module.abi-mismatch`, assembly never enters
process); after load the `[assembly: LauncherModuleContract(ModuleContract.Version)]` stamp must
equal the host's version.

Manifest schema **5** is exact (no legacy shim): identity, kind, distribution, permissions,
settings, capabilities, `contributes`, `requires`, optional `platforms`; unknown fields rejected;
package format **2**, signature **6** exact. v6 binds canonical descriptor, declarations, limits,
schema refs, routes/imports and every file path/size/SHA-256. Fields: [`module-schema.md`](module-schema.md);
checked numbers: [`compatibility-matrix.md`](compatibility-matrix.md).

## Reference

```xml
<PackageReference Include="Re.Module.Contracts" Version="0.1.0-pre" />
<PackageReference Include="Re.Module.Sdk" Version="0.1.0-pre" /> <!-- game modules also use kernel/UI/GameKit -->
<PackageReference Include="Re.Module.Analyzers" Version="0.1.0-pre" PrivateAssets="all"
                  IncludeAssets="runtime; build; native; contentfiles; analyzers" />
```

Pin the version tested (`0.1.0-pre`, assembly `5.0.0.0`, host contract 5). `Re.Module.Analyzers` is
independent; rules/suppression in [`module-analyzers.md`](module-analyzers.md). `FetchView`,
`FetchArt`, `ProductPresentation` and `Launcher*` payloads live in Contracts (no host/UI assembly for
a status page); `Re.GameKit` is supplied by the host/guest worker; Steam toolkit is at
`rook-modules/libs/Re.Steam` via `$(ModulesRoot)` and travels in packages.

The release line publishes `Re.Module.Contracts`, `Re.Module.Sdk`, `Re.Module.Testing` and
`Re.Module.Analyzers` at one version via `.github/workflows/sdk-release.yml` (`sdk-vX.Y.Z`, NuGet
Trusted Publishing, `NUGET_USER`, no long-lived key). `scripts/pack-sdk.sh` builds a local feed;
`scripts/check-sdk-consumer.sh` compiles a fresh-cache consumer and locks the contracts lib set
(no SkiaSharp/Spectre/SQLite deps). `tests/Re.Module.Sdk.Tests/PublicApi*.txt` locks public API
(`RL_UPDATE_SDK_API_BASELINE=1` for deliberate changes). Sample uses project refs to Contracts,
`Re.Abi`, `Re.Contracts.Commands`; `gate.sh` runs consumer/package checks.

A module implements `ILauncherModule`; a game contributes `IGameStatus` via `AddGame`; any module
adds plugins/commands/account providers/share adapters like first-party code. Extension modules can
depend on Contracts alone; games using kernel sessions/local paths/terminal UI reference Sdk.

## Conformance

`ModuleConformance.Inspect(new ExternalModule())` (and `kind: ModuleKind.Game` for games) runs
configuration with a capture builder and `Configure` on contributed plugins. It reports registration/
plugin exceptions; empty/duplicate module groups; duplicate plugin/game-status/account-provider/
share-game/launch-extension/store-integration/daemon-op ids; empty provider ids; game module with no
`IGameStatus` (`game.no-presence`); commands without `[Command]`, empty/duplicate ids; invalid typed
payloads (generic/abstract/interface/by-ref-like/void); `re.product/<root>.<path>` ids routed through
undeclared roots; owners/attachments naming undeclared plugins (`game.owner-undeclared`,
`attachment.plugin-undeclared`). It proves shape, not behavior/consent/isolation; add an acceptance journey.

## Contributions and seams

`Configure(IModuleConfiguration)` is current (legacy `IModuleBuilder`/`Register`/worker shims
removed). A module may add: plugins (`AddPlugin`) declaring commands/components/exports/points; one
`IGameStatus` per game (`AddGame`: setup, install evidence, capabilities, account binding, targets
from one local read); read-only doctor probes; account providers/share adapters/server browsers;
content-sort providers/launch extensions/store integrations; host-rendered `IModuleSurfaceProvider`
data-only surfaces ([`module-surfaces.md`](module-surfaces.md)); no process-session registration
(`IProcessSessions` is host-owned via `ModuleServices`; kernel launch workflow is the only consented
launch path).

A store integration (`IStoreIntegration`) supports one store kind (discovery, handoff launch, compat
prefix, capture roots, external identity); loader stages it in `StoreIntegrationRegistry`; generic
consumers (Recipes) resolve by pack-declared kind; packs keep generic `game.stores` +
`<kind>.discover|handoff`; missing integration leaves pack visible and refuses store actions cleanly.

A launch extension (`ILaunchExtension`) is not filtered by game id: it receives generic
`LaunchExtensionContext` and decides whether to act. `ExtendAsync` shapes preview/consent;
`PrepareAsync` patches files only after approval/recovery/plan approval, before hooks/main process,
failing `launch.extension-failed`. The game re-resolves in `StartAsync`; host starts transformed
process at kernel boundary; consent names applied ids. An unofficial access module is an installed
`IAccountProvider` + optional `ILaunchExtension`, not a game branch.

A game must call `AddGame` (`game.no-presence`). `AddGame(status, ownerPluginId)` hides the card
while the plugin is disabled and restores on re-enable; without owner it is generation-scoped. Wrong
owner leaves the game generation-scoped, does not apply mapping and reports the mismatch. `GameStatus`
projects to `LauncherGameView` (CLI) and `GameCard` (desktop); vocabulary subject kinds stay
host-owned/trusted even under `Unsigned` permissive plugin admission. `Image`/`Branding` (transparent
`Logo`, wide `Backdrop`, `GameLettering` `Block`/`Ink`/`Speed`) let Play fit logo/crop scene; absent/
unreadable logo falls back to display name; unknown style uses plain text; keep canonical
`DisplayName`. `SelectedIdentity` names selected account/offline profile; `SelectedAccountId`
remains for account-only consumers. `NextCommand` is exact CLI route + args; `LauncherGameView.Next`
is shell rendering; null keeps prose `Next`.

Account/share contributions collect during registration and apply to seeded registries only after
the whole load succeeds; duplicates reported by loader/conformance. Host provider registries use
`ProviderRegistry<TKey,TProvider>`: void direct registration; `*WithOwner` returns
`ProviderRegistration` for exact generation-scoped removal; duplicate policy, priority order,
revision/change events and `ProviderConflict` diagnostics. Registration implements
`IPluginAttachment` for `Attach`: deactivation/failure suspends, next activation resumes; host never
disposes attachments (generation unload does); stale handles ignore calls.

Points are declared with `DefineExtensionPoint` and static `Configure` contributions.
`WireMode.Serializable` resolves only static declarations; runtime `Contribute` refused
(`wire-runtime`); runtime values need `InProcessOnly`. `OnConflict.AskUser` prompts interactively;
non-interactive yields no candidate.

### Contract extension points

The additive lane lets modules define arbitrary points without a host allowlist (code sample:
`ExtensionPointContractDeclaration` + `ExtensionPointPolicy` + `Contribute` with
`ExtensionContractContribution` and `ContributionMeta`). Point contract carries point id, contract
id/version/optional digest and 1..32 bounded operations; contributions carry strict JSON descriptor
and handler receiving/returning bounded strict UTF-8 JSON or stable error code (no live object,
callback or ambient handle). The host broker owns cardinality, ordering, priority, conflict, minimum
trust, ownership/status verdicts; contribution ids are `<pluginId>/<localKey>`. Consumers use
`IExtensionContractRuntime` + `IExtensionContractPoint`; guests mediate via `extension.resolve`/
`extension.invoke` and guest providers run a fresh worker with outer consent forwarded (never
minted). Guest consumer → in-process provider enters `ExtensionOperationScope`; handlers resolve
paths via `ExtensionOperationScope.Current` (`ResolveReadableFile|Directory`,
`ResolveWritableFile|Directory`; null for trusted in-process callers), confined to caller's granted
roots, rejecting relative paths/symlink escapes; large/binary payloads stay on disk. Bounds:
descriptor ≤16 KiB, request/reply ≤48 KiB, host-call envelope ≤64 KiB; duplicate-key/depth/count
validation. ContractGen schema v2 accepts optional `extensionPoints` and emits typed `Handler`/
`Client` adapters with payload validation; v1 rejects them. Generic lane carries opaque strict JSON
for untyped operations; `grants.exports` is not generic enforcement. Legacy CLR generic points are
in-process only (`guest.legacy-extension-point`). See [`sandbox-protocol.md`](sandbox-protocol.md).

### Generic platform seams

- **Launch arguments:** `ApplicationLaunchRequest.Arguments` (≤256 entries, ≤4096 chars, no control) through `LaunchWorkflow`, bound to approved preview/consent.
- **External handoff:** `IExternalHandoff.HandoffAsync(ExternalHandoffRequest, ct)` for declared `store-app`/`external-uri` targets; `Target`, optional `Arguments` (refused for URIs), lowercase `Scheme`/`Name` matching a `launchables` entry; result `Started`/`ErrorCode`/`Error`/`ProcessId`. In-process uses `LocalExternalHandoff` (no PATH search; absolute/host-allowlisted regular executables; blocked local/file/network schemes); guests use host proxy with one-shot consent.
- **Store launches:** Bind a `store-app` launchable to `store` and `appId`. Declare a separate grant for each fixed `arguments` vector. The host compares the invocation with the admitted store's command; this does not grant general access to the client executable. For a writable install, `gameRoot` names a declared game root. The host resolves that app's directory for consent and provides its `StoreApp` metadata instead of mounting the entire containing library.
- **Selected files:** `ISelectedFileAccess` `StageInputAsync(SelectedFileStageRequest(sourcePath, destinationRoot))` copies one regular host file into a fresh private path under a writable root → `StagedSelectedFile(Path, Bytes, Sha256)`; `ExportOutputAsync(SelectedFileExportRequest(sourcePath, destinationPath, Replace))` copies one guest file to an exact destination → `ExportedSelectedFile(Path, Bytes)`. Bounds 2 GiB/file, absolute paths, no links/special files, exact normalized match, no widening; guest consent from `ParamControl.File|Directory` (+ `ParamEffect.Write|Delete` for write), fully qualified paths only; directory staging uses `IImportStaging`.
- **Credentials:** `grants.credentials[]` `usage: http` requires `header` (not transport/framing/`Content-*`) + secret-looking manifest `setting`, optional printable-ASCII `prefix`; injected per matching origin/redirect hop, never guest-visible; same-name guest headers refused; invalid/overlapping bindings fail closed (`optional: true` skips missing). `launch`/`tool` bind secret settings to distinct bounded placeholders; launch injects through approved workflows (merged with account material), tool substitutes/censors at `process-session.start`; `launchable.process-start` injects none. Details: [`security.md`](security.md).
- **Account launch materials:** `IAccountLaunchWorkflow.LaunchAsync(ApplicationLaunchRequest, AccountLaunchMaterialRequest, ct)` in `Re.Application.Launching` (host assembly, not thin SDK). Request bounded (account ≤256, capability ≤128, ≤16 params ≤1024, ≤32 distinct placeholders ≤128 no whitespace/control); secret materials need placeholders (`session-material-missing`, `session-material-unmapped`). `AccountSessionValue` defaults `Secret: true`; only explicit `Secret: false` is visible. Host acquires/injects `LaunchSecretMaterial` placeholders at process boundary, returns `AccountLaunchResult(Launch, VisibleValues)`, disposes lease on every outcome. Guests use proxy `launch.workflow.account-launch` requiring selected/authorized account, manifest capability, broker support and one-shot consent; direct broker calls refused. See [`accounts.md`](accounts.md).
- **Guest support:** commands, game/status, doctor probes, content-sort, share, netplay, server-browser (+join), launch extensions, attachments, vocabulary, fixed exports, contract extension points. Unsupported: `accountProvider`, `storeIntegration`, `daemonHandler`. Large share payloads use host chunked blob staging under 48 KiB inner / 64 KiB host-call envelopes; share apply gets one-shot consent only for declared prefixes/launchables.

### Package components

A package may carry privileged helpers inside its signed archive without another module id: put
bounded `components.json` beside `module.json` with `schemaVersion: 1` and up to 8 components (`id`,
safe relative `assembly` distinct from manifest, constructible `ILauncherModule` `entry` with
matching id and empty groups, `placement: "host-trusted"`). Signature v6 covers `components.json`
and assemblies. The parent loader loads `host-trusted` components in-process on the same builder;
they add plugins (contract points/exports) and account providers, not games/commands/other providers.
Publisher packages need a valid per-module unsandboxed grant; official trusted packages carry them
automatically; `force-guest` refuses/skips them. Use for required game-specific helpers
(`drg-codec`, `accounts.hytale`, `accounts.ss14`); independent optional providers publish separately.

### Per-module unsandboxed opt-in

`IModulesApi`: `PlanModuleUnsandboxedGrantAsync`, `GrantModuleUnsandboxedAsync`,
`PlanModuleUnsandboxedRevokeAsync`, `RevokeModuleUnsandboxedAsync`. Plans show action, identity/
version, descriptor/tree/package digests, assembly, verification/signer evidence, RID, profile scope,
placement policy/role/state, grant state/id/expiry, `CanApply`, refusal, risks/warnings/effects,
plan id/hash. Mutations require matching plan id/hash `ConsentGrant` with `Write` + `Execute`,
re-planned under exclusive lock; stale plans refused. Grant is profile-scoped in product store,
bound to exact identity, invalidated by update/identity/signer/platform/profile change.
`force-guest` ignores grants; malformed rows fail closed; revocation keeps audited tombstone; no
guest-failure fallback. CLI `rl module unsandboxed plan|grant|revoke`; desktop implements reviewed
plan/grant/revoke with raw plan + hash acknowledgement. See [`security.md`](security.md).

### Content, save and capability interfaces

A game's one `IGameStatus` may also implement `IContentGame`, `IContentApply`, `IContentEdit`,
`ISaveGame`, `IGameUpdate`, `IGameVerify`, `IGameUpdateGate`, `IGameVersions`, `IGameLaunchGate`,
`IDiagnostics`, `ICaptureSource`, `IContentUpdate`, `IBackupGame` or `INetplayGame` (discovered by
type from `IGameStatusRegistry`; one identity/lifecycle).

- `Targets` is the canonical workspace list (instances/profiles/global) with `GameTargetKind`/`Isolation`/`Rules`; legacy `Instances` projected. `IGameTargetSwitch` routes activation (`rl targets list|use`); sharing/content/saves/launch share ids.
- `IContentGame` returns profiles (entries/version policy/source prefixes), searches catalog, resolves exact packages (preview): `rl content list|search|plan`. `IContentApply` applies after explicit consent (`rl content install` needs `--yes`; `--allow-download` network grant); game refuses before effects on missing grant, returns exact closure, `content.no-apply` if absent; `NextCommand` continuation. Single-install games use `ContentInstanceIds.Single`; profile/instance games use owned ids; progress tokens `resolve`/`download`/`write`/`verify`/`complete`.
- `IContentEdit` enables/disables/orders/sorts declared content and returns the updated profile; unsupported → `ContentCapabilityException(EditUnsupported)`, unconfirmed → `ConsentRequired`; `Order` zero-based active position; `Conflicts`/`Warnings` describe installed set; `rl content show|enable|disable|order|sort`.
- `IGameUpdate` updates install only (`CheckAsync`/`ApplyAsync`); `Mandatory` is ecosystem rule and only pre-launch blocker; external launcher patching → `ExternalCommand` + `ApplyAsync` refuses `game-update.not-owned`. `IGameVerify` read-only file check/repair, never moves version; repair fetch needs `AllowDownload`; `ChecksKind` files/presence/manifest.
- `IGameUpdateGate`/`IGameLaunchGate` compose content policy + mandatory check (`LaunchGateDecision`); content failures warn, mandatory update blocks; `GameUpdateSettingKeys.Strict` blocks failed mandatory check for `RequiresCurrentVersion`, default fail-open; CLI supplies gate, `LaunchWorkflow` does not. `IGameVersions` answers installable versions (`rl game versions list`, `--install-version`; unsupported → `game-update.version-unsupported`). Neutral surfaces: `rl game update list|check|apply`, `verify|repair`; content updates stay `rl content update`.
- `ISaveGame` returns `SaveSet` (absolute roots, ids, exclusions, retention); `SaveSnapshotWorkflow` owns capture, manifest, confirmation, safety snapshot, retention, restore confinement; `rl saves list|create|restore|delete`; game never stores its own snapshot component. `IBackupGame` returns `BackupSet` items classified `Metadata`/`LocalContent`/`RemoteContent`/`Excluded`; platform owns archives/traversal/digests/`backup-manifest.json`; remote items need locator + SHA-256; `RestoreAsync` re-fetches/verifies/repairs metadata (failures fail restore); `rl backup restore` owns verification/staging/apply/`product.db.restore`. Missing capability = incomplete archive omission; `IExternalStoreGame` omissions do not clear completeness. `IContentReferences` lists snapshot blobs; collectors union before deleting.
- `IDiagnostics` declares exact log/crash/system files and stable findings; `DiagnosticsWorkflow` validates paths/clamps/dedupes/caps; `rl diagnose --game ID --instance ID` (`--strict`); read-only, bounded, redacted, no network/write/launch. `ICaptureSource` declares `CaptureRoot` (id, instance, absolute dir, suffixes, image/video); platform validates/scans/bounds, reads metadata only; `rl captures list|open|share`.
- `IContentUpdate` mutates content not install (admitted for `ManagesInstall`/`HasMods`); check read-only, apply reuses governed mutation; missing pair → `Available=false` + refresh command; modes `manual`/`on-launch`/`always`/`high-priority` and optional `HH:mm-HH:mm` window; `updates.max-concurrency`; commands `rl content update list|policy|apply|run`; daemon evaluates always/high-priority every six hours; failures warn and never block; external stores never expose it.
- `PartyInviteRegistry` + `IPartyInviteSource`/`IPartyJoinService`; invites carry code/game/expiry/optional size; joins explicit after confirmation. `NetplayGameRegistry` + `INetplayGame` (`DiscoverHostAsync`, `LaunchJoinAsync`); owner-scoped registration; games never own tunnels.

### Test host

`Re.Module.Testing` builds the real `PluginHost`, real `ReCliApplication` parser/dispatcher and an
in-memory boundary; not a launcher/sandbox; ships beside SDK and depends on It (`PackageReference
Re.Module.Testing 0.1.0-pre`). `ModuleTestHost.StartAsync(new AcmeModule())` exposes `Commands`
(routes like `re.product/acme.hello`), `Games`, `RunAsync("acme","hello","world")`, plus live
`Host`, doctor probes, claimed daemon kinds and registries. `ModuleTestHostOptions` supplies shared
`ModuleServices`, prompt, progress, flags, deployment config and `TrustLevel`; defaults are
deterministic in-memory store/events/jobs/vault, recording progress, real `IProcessSessions` under
temp root and non-interactive `TestPrompt` (`AnswerConfirm`/`Text`/`Secret`/`Selection`;
`TestHttpHandler`, `TestAccounts`, `TestProcessSessions`). Seeded services: `IPlatformEnvironment`,
`IHostInfo`, `IProcessQuery`, `IJavaRuntimeProbe`, `TimeProvider`, `ProductPaths`,
`KernelWorkspace`, `ReconciliationWorkflow`, `LaunchWorkflow`, `IPlayStats`/`IPlayTracker`; host
registers `PlatformVocabularyPlugin` at `Trusted` so `Unsigned` modules can contribute subject kinds
and exercise launches. `rl module show` reads manifest audit/`contributes.games` without loading;
`rl module list --health` adds load/activation state and refused extension-point verdicts attributed
to the module; provider conflicts expose first-wins collisions. Host does not exercise SQLite, JVM,
Steam, terminal or network. `PinnedArchiveHarness` runs installer/FOMOD planners only after a
fixture SHA-256 matches (`PinnedArchive`, `PlanAsync`, `PlanFomodAsync`; mismatch → `PinnedArchiveException`).

## Scaffold and manifest

`rl module new Acme.Game --output ~/src` writes `<Name>.csproj`, `module.json`, module class, README,
`AGENTS.md` and `tests/<Name>.Tests`; ships without grants; module project carries build-only
`Re.Module.Analyzers` (or sibling project with `--contracts-project`) so `ROOK0001`/`1001`/`1002`/
`1010` fail the first build. Manifest is schema 5/package 2/signature v6/`kind: "game"`, derives
command root from module id and declares `contributes.games` (`eco:<id>` matching `GameStatus.Id`).
`--template extension` produces `kind: "extension"`, no game status, full in-process API (no grants
for in-process-only families), a bounded `<Stem>Contract.cs` sample extension point and a host test.

Generated tests start with `ModuleConformance.Inspect`; with `Re.Module.Testing` supplied/inferred
they load through the real host and run one command. Existing targets are refused, not merged.
`--contracts-project ./src/Re.Module.Contracts` infers `Re.Module.Testing`; explicit
`--testing-project`/`--testing-version` wins. Source CLI uses local project refs; installed release
uses `sdk-feed/` beside the launcher and writes a generated `nuget.config`. Packages `0.1.0-pre` are
on nuget.org; bundled feed is offline fallback. `scripts/check-sdk-template.sh` proves the feed;
`scripts/check-module-template.sh` proves detection, pack, verify, install, execution; `gate.sh` runs
both. Module project excludes `tests/**/*.cs`. Commands: `rl module check <dir> --tests --load`,
`rl module pack <dir> --key publisher.pem`, `rl module verify <archive> --trust-key <pub> --trust-mode pinned`;
`check` is the source gate, `pack` strips host-provided assemblies and host-native SQLite/Skia
assets, writes `provenance.json`/signs v6 and writes the archive, `verify` is the consumer gate.

Manifest must be exact schema 5 with required `schemaVersion`, `id`, `assembly`, `entry`; schemas
1–4 refused. Example: `{"schemaVersion":5,"packageFormat":2,"id":"external-sample",
"version":"0.1.0-pre","assembly":"Re.Sample.ExternalModule.dll",
"entry":"Re.Sample.ExternalModule.ExternalModule","minHostApi":5}`. Optional `platforms` restricts
loadable hosts. Full fields: [`module-schema.md`](module-schema.md).

## Compatibility, release and signing policy

- Assembly contract: pre-load PE reference names Contracts major 5 and post-load stamp matches; both refuse before types run. Manifest schema 5 only; unknown fields rejected; renaming/removing a field is breaking.
- Dependencies: `requires` carries id/optional semantic range/optional; normalized with `after`/`afterOptional`; missing required skips module + dependents. `minHostApi` values outside `1..ModuleContract.Version` refused; PE reference and stamp still enforce current contract.
- Public API baselines cover Contracts and bundled host assemblies; this page is descriptive. Four packages share one version via `sdk-release.yml`; prereleases below 1.0.1 unattended, stable needs both approval variables ([`releasing.md`](releasing.md)). Entry-surface changes bump `ModuleContract.Version` and force rebuilds.
- Trust: `RL_MODULE_TRUST_MODE=permissive` (default) loads unsigned modules but verifies declared digest/signature; `pinned` requires matching digest + signature. `RL_MODULE_TRUST_KEY` supplies anchor (private key refused); launcher embeds official anchors; `RL_MODULE_TRUST_KEYS` stages ordered anchors.
- Only signature v6 accepted: domain-separated canonical JSON descriptor (`rook.module.descriptor.v6\n`) from `ModuleDescriptorCanonical`, binding publisher, identity, schema 5 declarations, graph, platforms, routes/imports/scopes and every file path/size/SHA-256; v1–v5/legacy text refused. Verification records `Unsigned`, `DigestOnly` or `Signed`.

### Revocation feed

Without a local file, `rl module audit`, `verify` and `module registry install` fetch
`https://raw.githubusercontent.com/rookstudio/rook-registry/registry/revocations.json` (jsDelivr
mirror fallback). `RL_MODULE_REVOCATIONS` wins as local path; `RL_MODULE_REVOCATIONS_URL` replaces
the URL without mirror. Startup/load never fetch. Transport is https-only, bounded, manual redirects
re-checked per hop. Must verify against revocation anchor (`RL_REVOCATION_TRUST_KEY` + optional
previous, or module trust set if no separate anchor); tampered/unsigned refused, never treated as
empty. Cache `$XDG_CACHE_HOME/rook/revocations.json` for 15 minutes; outage reuses cached copy inside
grace; 404/unreachable is a warning unless pinned trust with explicit `RL_MODULE_REVOCATIONS_URL`
(failed/stale verification refuses). Publish from `rook-registry`:

```bash
./scripts/build-revocations.sh --key /secure/registry-private.pem
./scripts/release-registry.sh registry-v2026-12-07.1 --key /secure/registry-private.pem
```

`build-revocations.sh` writes an empty signed document (`issuedAt`, `expiresAt`, `revoked: []`);
withdrawals are deliberate builder edits + re-sign. `release-registry.sh` publishes it plus signed
`relays.json`/`relay-revocations.json`; private key never enters the repo. `module
install|update|rollback` append accepted manifests to `<module-root>/.trust/modules.json` under a
lock: audit evidence, not a grant; loader never consults it.

## Publishing and local distribution

Checklist: build against contract 5 (`minHostApi: 5`, `schemaVersion: 5`, `packageFormat: 2`,
`contributes.games`/`requires`); keep conformance empty in CI; add fake-service acceptance journey;
ship only `module.json`, assembly + private deps; run `scripts/check-module-provenance.sh --strip
<publish-root>` (removes host-provided assemblies and host-native SQLite/Skia assets, writes
`provenance.json`, fails on differing shared assemblies; `Re.Steam` stays module-local but copies
must match); ship `sha256`, `signature`, `signatureAlgorithm` for redeployable packages and verify
pinned.

```bash
rl module list
rl --json module list
rl module audit
rl module verify ./Re.Sample.ExternalModule | game-0.1.0-pre.tar.gz
rl module install ./Re.Sample.ExternalModule | game-0.1.0-pre.tar.gz
rl module install ./Re.Sample.ExternalModule --replace
rl module update game-0.1.0-pre.tar.gz
rl module registry update --all
rl module rollback external-sample
rl module remove external-sample --yes
rl module cache prune --dry-run
rl module cache prune --days 30 --keep 10 --yes
rl module lock
rl module restore [--lock ./modules.lock.json]
```

Successful mutations are visible to the next invocation and ask a running daemon to reload its
generation. `verify` inspects manifest/schema/API, digest, signature, revocation, ABI, entry
metadata, deps and file tree without loading (`--load` only requests structural entry metadata).
Mutations stage through the same data-only inspection; package code never runs; next startup places
by host policy. `registry update ID|--all` uses the same path (local dirs skipped, bundled never
replaced; `--all` is one transaction across all roots). Registry install/update writes a receipt
under `.receipts/` with resolved edges; `audit` checks receipts; `remove` refuses to break one.
Successful mutations refresh `modules.lock.json`; `restore` downloads exact URLs/digests, validates
and commits one journaled transaction; local archives carry absolute path/digest and restore while
present; local dirs cannot restore. `cache prune` deletes documents/archives older than `--days`
keeping newest `--keep`, never modules/receipts/backups.

Durable modules get `IStore`; SQLite/in-memory also expose `IStoreAtomic` for cross-process
insert-if-absent/read-modify-write (use when multiple processes may write; `ComponentStore` refuses
component kinds on the atomic path). Older component versions are quarantined by default;
`builder.Component<T>(oldJson => migratedJson)` opts into semantic migration (durable intent, clone,
deserialize, CAS, `done`; concurrent retry; crash replay; null/throw → `failed` + quarantine;
quarantined rows retried once a migration/repair is declared). `Repair = true` is the additive-shape
option (`ComponentStore.Repairs`); `SilentRepair` rewrites without recording.

`module list` reports roots, trust mode, revocation freshness, trust-history state, versions/entries/
assemblies, verified trust evidence, permissions/settings, origin and trusted-code warning.
`module audit` verifies installed manifests without loading/config, reports evidence, permissions,
revocation/trust-history findings and exits non-zero on findings. `install` accepts directory or
`.zip`/`.tar`/`.tar.gz`/`.tgz` with `module.json` at root or one top-level dir; stages and inspects
data-only before moving to `<root>/<id>`; replacement needs `--replace`, removal `--yes`; both report
daemon reload; failed checks leave no target/clean staging.

`after` is ordering + dependency: missing required dependency skips module + dependents; removal
refuses while dependents exist; `afterOptional` is ordering-only; cycles reported. Writable root
defaults to `$XDG_DATA_HOME/rook/user-modules` (`$RL_MODULES` override); bundled modules load first
and cannot be shadowed. `update` requires installed module and atomically replaces; failed validation
leaves old dir. `--replace`/`update` retain previous dirs under `<root>/.backups/<id>/<timestamp>`
(newest three); `rollback` validates/restores newest and keeps replaced current dir.

### Signed index, ranges and official registry

Signed index (`re.module-index`, schema 1) carries `issuedAt`/`expiresAt`, `modules[]` with `id`,
`version`, relative `path`, `sha256` of `module.json`, `dependencies` (`id`, `range`), plus
`signatureAlgorithm: ecdsa-p256-sha256` and `signature`. Canonical text: `kind`, schema, `issuedAt`,
`expiresAt`, then one tab-separated line per id/version-ordered entry
(`id\tversion\tpath\tsha256\tdepId=range,...`), signed with the pinned module key. `rl module index
verify <index>` checks signature/freshness/digests/ranges without loading. `rl module index install
<id> --index <index> [--range '<range>']` resolves highest versions, stages/validates the dependency
set via the production loader, then commits with backups/trust history. Diamonds need one version
satisfying every range. Range tokens: `*`, exact `1.2.3`, comma/space comparisons (`>=1.2.3 <2.0.0`),
`^1.2.3` (same major), `~1.2.3` (same major/minor); prerelease identifiers compare semantically.

`rl module registry` reads a signed `re.module-registry-index` from `RL_REGISTRY`, `--registry` or
the configured default, routing to independently published schema-3 children. Offers may carry
closed `triggers` tokens (e.g. `app-installed:steam`) matched by the host detector as discovery
suggestions only; never paths/commands/authority. Schema 1/2 children refused. Commands:
`rl module registry list`, `install <game> [--with <provider>]`, `verify --registry ./index.json`,
`check registries/acme --trust-key keys/acme-public.pem`. Typed daemon API exposes plan-first module
install for official add-ons/third-party signed offers and `QueryApplicationInstallTriggersAsync`
([`delivery.md`](delivery.md)). Default source:
`https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json` (jsDelivr mirror);
`RL_REGISTRY`/`--registry` override. Transport is https-only with redirects re-checked per hop;
optional modules never selected implicitly; registry format/signing owned by
`rook-registry/docs/registry.md`.

Desktop discovers integrations before installing them. Use [signed discovery tags](../../rook-registry/docs/registry.md#discovery-links)
for optional providers and exact store identities. Declare a dependency only when the module cannot
work without it. Discovery does not replace checking runtime capabilities.

Publisher signing (private key outside launcher): `scripts/sign-module.sh ./Re.Acme.Game
publisher-private.pem`, then verify with `RL_MODULE_TRUST_MODE=pinned
RL_MODULE_TRUST_KEY=$PWD/publisher-public.pem rl module verify ./Re.Acme.Game`. The script lists
every regular file except `module.json` (all DLLs, entry, PDBs, data), sorts by ordinal path, emits
the canonical descriptor and signs ECDSA P-256/SHA-256. `scripts/check-module-signing.sh` exercises
emitter/verification; host accepts only v6.
