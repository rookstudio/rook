# External module SDK

Status: current · Owner: rook · Read next: [game-module.md](game-module.md), [guest protocol](sandbox-protocol.md)

`Re.Module.Contracts` is the contract assembly and package. It owns the module entry contract
(`ILauncherModule`, `IModuleConfiguration`, `ModuleCommandGroup`, `ModuleServices`, `ModuleOptions`,
`ModuleContract` and the assembly stamp), the conformance check, the product-command ergonomics a
module declares, the account and share seams, and the progress/daemon submit contracts. It bundles
only `Re.Abi`, `Re.Contracts.Commands`, `Re.Contracts.Games`, `Re.Vocab.Core` and
`Re.Kernel.Contracts`, and declares only `Microsoft.Extensions.Logging.Abstractions` (the ABI
exposes `ILogger` on activation and execution contexts).

`Re.Module.Sdk` is the thin authoring package: it contains the module entry/contract surface and
the manifest schema, with no `Re.Host`, `Re.Kernel`, `Re.Application`, `Re.Accounts`,
`Re.Product`, `Re.Platform.Local`, `Re.Cli.UiKit`, `Re.GameKit`, database, rendering or native
implementation dependency. The host runtime, product workflows and test harness live in the
launcher and in `Re.Module.Testing`, never in the SDK package. The Steam toolkit remains
provider-owned under `rook-modules/libs/Re.Steam`.

It is a **compile and shape boundary**, not a sandbox by itself. Manifest `execution` accepts only
`in-process` (or absent/empty); `ModuleExecution.Isolated`, `RL_MODULE_WORKER` and the legacy
self-hosted worker protocol were removed at contract 5. Execution placement is host-owned policy,
not a module choice. `modules.placement` (`RL_MODULE_PLACEMENT`) applies the same placement ladder
to official add-ons and third-party registry modules:

| Value | Placement |
|---|---|
| `official-guest` (default) | Modules carrying `sandbox.grants.json` run in the guest when the guest runtime is available; modules without grants, and granted modules on platforms without a guest runtime, run in-process. A valid per-module unsandboxed grant overrides guest placement for that exact identity. |
| `official-in-process` | Official add-ons run trusted in-process even when they carry grants (fast path); third-party modules keep the same grant/no-grant ladder as `official-guest`. |
| `in-process` | Compatibility escape hatch: the guest sandbox is disabled and every admitted module runs in-process. Grants are ignored for placement and host-trusted components are allowed. |
| `force-guest` | Strict mode: every official and third-party module must carry signed `sandbox.grants.json` and run in the guest; missing grants, missing guest runtime and unsandboxed grants are refused with no in-process fallback. |

Protected release members stay in-process and are not grant-eligible. Guest placement is qualified
on Linux x86-64 only; a guest dispatch failure never falls back in-process. On Linux, missing guest
controls fail closed with `sandbox.unavailable`, and an absent grant approval fails closed with
`sandbox.grant-consent-required`. Policy changes apply on startup or the next generation, never per
invocation.

Every game module — official and third-party — uses one authoring and integration model:
declarative commands and descriptors plus typed host-owned capabilities and operations. Official
status changes admission, trust and placement only, never the module API surface
([ADR 0009](adr/0009-unified-game-module-contract.md)). Third-party modules without
`sandbox.grants.json` run in-process with the full `IModuleConfiguration` API by default; guest
placement is optional and requires signed grants plus guest acceptance. Privileged effects
(launch/process, content deploy, accounts/session material, HTTP and selected files) stay
host-owned through the same seams for both placements. `sandbox.grants.json` is a signed capability
declaration for guest execution, not a module-selected mode and not an authority grant; host
consent/admission/placement decide use. Official packages without grants are accepted in transition
in-process only (not force-guest eligible), but all new/migrated official games must ship signed
grants and pass guest acceptance, and CI must exercise both placements for grants-bearing official
games. Sunrise, SS14, the HoYo family (Genshin, Honkai, HSR, ZZZ), RimWorld, Terraria, Minecraft,
Hytale and DRG are guest-migrated.
DRG's required `drg-codec` host-trusted component travels inside the
single `drg` package (`components.json`) as a contract provider (no grants); `force-guest`
refuses/skips it. Hytale's `accounts.hytale` and SS14's `accounts.ss14` account providers are
host-trusted components inside the single `hytale` and `ss14` packages (`components.json`), not
separate add-ons. `drg-mint` is an independent optional package contributing through
`drg/integration@2` without modifying DRG source. In-process official code remains trusted
and can technically bypass API conventions; the guest placement is the enforced boundary.

Signed manifests, canonical descriptor
v6, package format 2, the release inventory and the official-addon snapshot decide which bytes the
host admits, not what an executing in-process module is allowed to do. Guest modules run through
the confined worker and host-call bridge; secrets and configuration are attenuated per plugin. See
[`security.md`](security.md).

## Status

External module development is **supported** through the same contract, SDK, test host, scaffold
and packaging workflow as official modules. Official status changes admission, trust and placement
only; it never unlocks a private API. Contract version 5 is the current authoring contract; guest
placement is optional, requires signed `sandbox.grants.json`, and is qualified on Linux x86-64.
See [`../STATUS.md`](../STATUS.md) for repository status.

## Quick start for module authors and agents

Start with the scaffold; it creates a buildable module, tests, manifest and an `AGENTS.md` contract:

```bash
rl module new Acme.Game --output ~/src                 # game module
rl module new Acme.Plugin --output ~/src --template extension
cd ~/src/Acme.Game
rl module check . --tests --load
rl module pack . --key publisher.pem
rl module install ./artifacts/modules/acme-game-1.0.0.tar.gz
```

A generated module ships **without** `sandbox.grants.json`. Under the default `official-guest`
policy it therefore runs in-process with the full `IModuleConfiguration` API and no sandbox
approval. `IModuleConfiguration` is identical for official and third-party modules:

| Configuration call | In-process | Guest |
|---|---|---|
| `AddPlugin`, `AddGame`, `AddDoctorProbe`, `AddContentSortProvider`, `AddLaunchExtension`, `AddShareGame` | yes | yes |
| contract extension points (`DefineExtensionPoint` / `Contribute`) | yes | yes |
| `AddAccountProvider` | yes | no — in-process only |
| `AddStoreIntegration` | yes | no — in-process only |
| `AddDaemonHandler` | yes | no — in-process only |
| legacy CLR `DefineExtensionPoint<T>` / `Contribute<T>` | yes | no — `guest.legacy-extension-point` |

To opt into guest isolation, add `sandbox.grants.json` with explicit nouns, prove guest acceptance
with the host tests, and keep the default policy (or set `force-guest` to require sandboxing for
every module). To disable the guest sandbox when it causes trouble, set
`modules.placement=in-process` (or `RL_MODULE_PLACEMENT=in-process`); this is the explicit
compatibility switch and applies to every admitted module. The desktop Modules screen also exposes
per-module reviewed unsandboxed grants/revocations. See [module sandbox](module-sandbox.md)
and `samples/Re.Sample.ExternalModule` for a compiled example.

## Contract version

`ModuleContract.Version` is **5**. It carries the contribution model: one `IGameStatus` per game,
a game-neutral `LauncherInstanceView`, typed launch refusals, a seeded platform service set and
the declarative `contributes` catalog (`games`, `commandRoots`). A module compiled against any
other stamp is refused and must be rebuilt against host contract 5
(`Re.Module.Contracts` package 0.1.0-pre, assembly 5.0.0.0).

Admission happens twice, in this order:

- Before `Assembly.LoadFromAssemblyPath`, the loader reads the module assembly's PE metadata and
  requires its `Re.Module.Contracts` assembly reference to have the host's major version. A
  mismatched or missing reference is refused with `MODULE_ABI_MISMATCH` /
  `module.abi-mismatch`, naming both versions, and the assembly never enters the process.
- After load, the `[assembly: LauncherModuleContract(ModuleContract.Version)]` attribute must name
  exactly the host's version. That stamp remains the second check for an assembly that lies about
  or omits its reference.

The manifest schema is separate from the assembly contract. `module.json` schema **5** is exact:
missing or legacy schema versions are refused without a shim. Schema 5 carries identity, kind,
distribution, permissions, settings, capabilities, `contributes` (`games`, `commandRoots`),
`requires` and the optional `platforms` list; unknown fields are rejected and package format **2**
and signature version **6** are exact. Rebuilt modules declare `"minHostApi": 5` and
`"packageFormat": 2`; signature v6 binds the canonical JSON descriptor, declarations, limits,
schema references, routes/imports and every file path, byte size and SHA-256.

## Reference

```xml
<!-- extension module: commands, game status, account or share contributions -->
<PackageReference Include="Re.Module.Contracts" Version="0.1.0-pre" />

<!-- game module: also opens kernel sessions, renders terminal UI, uses GameKit/Steam helpers -->
<PackageReference Include="Re.Module.Sdk" Version="0.1.0-pre" />

<!-- opt-in compile-time checks; build-only, never flows to consumers -->
<PackageReference Include="Re.Module.Analyzers" Version="0.1.0-pre"
                  PrivateAssets="all"
                  IncludeAssets="runtime; build; native; contentfiles; analyzers" />
```

The analyzer package is independent of the three contract packages: it validates `[Command]`
declarations, the module contract stamp and direct host references without adding a dependency or
changing the compile surface. See [`module-analyzers.md`](module-analyzers.md) for the rule IDs,
the MSBuild `ROOK0001` check and suppression guidance.

Pin the version you tested. The current source line is `0.1.0-pre` with assembly version `5.0.0.0` and
host contract 5. `dotnet add package` resolves the newest published version, which may not be this
line; use an explicit version in the project file.

`FetchView`, `FetchArt`, `ProductPresentation` and the `Launcher*` payloads live in
`Re.Module.Contracts`; a game's mandatory status page therefore needs no host or UI assembly.
`Re.GameKit` is a compile surface shipped in `Re.Module.Sdk`; the Steam toolkit lives with the
Steam provider at `rook-modules/libs/Re.Steam` and modules reference it through `$(ModulesRoot)`.
At runtime the loader treats both as module-owned, so a package carries the copy it was built
against.

The release line publishes `Re.Module.Contracts`, `Re.Module.Sdk`, `Re.Module.Testing` and the
opt-in `Re.Module.Analyzers` at the same version through
`.github/workflows/sdk-release.yml` (tagged `sdk-vX.Y.Z`). The workflow uses NuGet
Trusted Publishing: configure the repository policy on nuget.org and set the NuGet profile name in
the `NUGET_USER` secret; no long-lived API key is stored in GitHub. Inside this checkout, build the
same feed locally with
`scripts/pack-sdk.sh`; `scripts/check-sdk-consumer.sh` compiles a consumer against it with a fresh
package cache. The generated module scaffold uses the released package version by default, so a
consumer outside this tree does not need a source checkout or a project reference.

The in-tree sample uses project references because a local project reference does not flow through
the package's `PrivateAssets` boundary, and it names only the contract assemblies:

```xml
<ProjectReference Include="..\..\src\Re.Module.Contracts\Re.Module.Contracts.csproj" />
<ProjectReference Include="..\..\..\rook-core\src\Re.Abi\Re.Abi.csproj" />
<ProjectReference Include="..\..\..\rook-core\src\Re.Contracts.Commands\Re.Contracts.Commands.csproj" />
```

`dotnet pack src/Re.Module.Contracts/Re.Module.Contracts.csproj -c Release` produces the contract
package: exactly `Re.Module.Contracts`, `Re.Abi`, `Re.Contracts.Commands`, `Re.Contracts.Games`,
`Re.Vocab.Core` and `Re.Kernel.Contracts`. It declares only the logging abstraction and contains no host,
kernel implementation, local path, UI kit, Skia, Spectre or SQLite assembly. `dotnet pack
src/Re.Module.Sdk/Re.Module.Sdk.csproj -c Release` produces the full package: the same contract
assemblies, the compatibility shim and the host, kernel, local path, UI kit and product
implementation assemblies with their public NuGet dependencies. `dotnet pack
src/Re.Module.Testing/Re.Module.Testing.csproj -c Release` produces the test-host package; it
depends on `Re.Module.Sdk` and the published Respect.CommandLine packages, and carries `Re.Cli`
and `Re.Testing`, which are not standalone packages.

`scripts/check-sdk-consumer.sh` publishes the Contracts and SDK packages at the exact `<Version>` into
`artifacts/sdk-feed`, restores each from a fresh package cache with source mapping, and compiles a
consumer against it. The full consumer touches account, share, application, host, UI, kernel and
platform types; the contracts consumer declares commands, an account provider and a share adapter
without naming any implementation assembly. The script also locks the contracts
package lib set and rejects a nuspec dependency on SkiaSharp, Spectre or SQLite, so the thin
surface cannot silently regrow.

`tests/Re.Module.Sdk.Tests/PublicApi.Re.Module.Contracts.txt` locks the contract assembly and
`PublicApi.*.txt` locks each bundled host assembly; a shape change must update the baseline
deliberately (set `RL_UPDATE_SDK_API_BASELINE=1` for one test run). This is an API compatibility
gate, not a semantic versioning oracle: runtime behavior still needs the conformance and acceptance
suites.

A module still implements `ILauncherModule`; a game contributes one `IGameStatus` through
`AddGame`, while any module contributes `IPlugin`s, commands, account providers and share adapters
exactly as a first-party module does. The SDK exists so an author does not have to reference
`Re.Cli.App`, `Re.Modules` loader internals or the GUI. An extension module can depend on
`Re.Module.Contracts` alone; a game module that opens kernel sessions, uses local path services or
renders terminal UI references `Re.Module.Sdk`. Official and third-party modules use this same
authoring and integration surface; official status changes admission, trust and placement only,
never the module API surface. A module placed in-process runs as trusted startup code with the
same caveats; a grants-bearing module is placed in the guest when host placement policy selects
the guest, as described in [`security.md`](security.md). In-process official code remains trusted
and can technically bypass API conventions; the guest placement is the enforced boundary.

See `samples/Re.Sample.ExternalModule/` for a complete one-file module and `module.json`.
`scripts/check-sdk-consumer.sh` packs both and builds a throwaway consumer against each;
`scripts/check-testing-package.sh` does the same for `Re.Module.Testing`; `gate.sh` runs both on
every full gate, so the packages cannot silently lose a bundled contract or regrow an
implementation dependency.

## Conformance

```csharp
using Re.Module.Sdk;

var report = ModuleConformance.Inspect(new ExternalModule());
if (!report.IsValid)
{
    foreach (var issue in report.Issues)
        Console.Error.WriteLine($"{issue.Code}: {issue.Message}");
}
```

A game module passes its manifest kind so the check covers the overview contract:

```csharp
var report = ModuleConformance.Inspect(new AcmeModule(), kind: ModuleKind.Game);
```

The check runs module configuration with a capture builder and `Configure` on every contributed plugin. It
reports:

- a registration or plugin-configuration exception;
- empty or duplicate module groups;
- duplicate plugin, game-status, account-provider, share-game, launch-extension,
  store-integration or daemon-operation ids;
- an empty account-provider, share-game, launch-extension or store-integration id;
- a game module that contributes no `IGameStatus` (`game.no-presence`);
- a command type without `[Command]`, an empty id, or a duplicate id;
- an invalid typed payload (generic, abstract, interface, by-ref-like or `void`);
- a command whose `re.product/<root>.<path>` id routes through a root no module group declares;
- a game owner or attachment naming a plugin the module does not declare
  (`game.owner-undeclared`, `attachment.plugin-undeclared`).

It does **not** prove behavior, consent correctness or isolation. Add a module-owned acceptance
journey for those; the repository's `tests/Re.Module.Sdk.Tests` proves the external sample passes
the shape check.

### Contributions

`IModuleConfiguration` is the host-owned configuration seam passed to `ILauncherModule.Configure`.
The legacy `IModuleBuilder` / `Register` authoring names and schema/worker shims are removed; `Configure(IModuleConfiguration)` is the current host-owned configuration entry.
A module may add:

- plugins (`AddPlugin`) that declare commands, components, exports and extension points;
- one game status (`AddGame`) per game: setup steps, install evidence, capabilities, the account
  binding and every instance the game owns, returned from a single local read;
- read-only doctor probes (`AddDoctorProbe`);
- account providers (`AddAccountProvider`), shared-profile adapters (`AddShareGame`) and
  server browsers through the seeded `ServerBrowserRegistry`;
- content-sort providers (`AddContentSortProvider`), launch extensions (`AddLaunchExtension`) and
  store integrations (`AddStoreIntegration`);
- no process-session registration: `IProcessSessions` is host-owned and available through
  `ModuleServices` for a module-owned long-lived process. The kernel's approved launch workflow
  remains the only path for a consented game launch.

A store integration implements `IStoreIntegration` for one store kind (for example a client
library with app discovery, handoff launch, compatibility prefix, capture roots and external
identity). The loader stages it in `StoreIntegrationRegistry`; generic consumers such as the
Recipes module resolve it by pack-declared store kind and never reference a store toolkit or type.
A pack keeps its generic `game.stores` entry and `<kind>.discover`/`<kind>.handoff` primitives;
a missing integration leaves the pack visible but refuses store-dependent actions cleanly.

A launch extension implements `ILaunchExtension` and is not filtered by game id in the host: it
receives a generic `LaunchExtensionContext` (target, resolved subject, request and derived game
identity) and decides whether to act. `ExtendAsync` shapes the description shown in preview and
consent; the host runs extensions in deterministic id order and always restores the ecosystem's
`Secrets` and `Ownership`. `PrepareAsync` may patch files only after explicit approval, recovery
and approval of the plan, before any pre-launch hook or main process starts; an extension failure
returns `launch.extension-failed` before a process effect. The game still validates its own
re-resolution in `StartAsync`, while the host starts the effective extension-transformed process
at the kernel boundary, so a side module can add access or launch behavior without editing the
game module. Consent text names the applied extension ids. Registering an unofficial access
module is therefore an installed `IAccountProvider` plus optional `ILaunchExtension`, not a
conditional branch inside a game package.

A game module must call `AddGame`; the loader refuses a `kind: "game"` manifest that contributes
no game status, and conformance reports `game.no-presence`. Passing the owning plugin id
(`AddGame(status, MyProductPlugin.Id)`) hides the card while that plugin is disabled and restores
the same registration when it is re-enabled; without an owner the card stays module-generation
scoped. The loader verifies that the owner belongs to the same module. A typo does not hide the
card or borrow another module's plugin: the game stays generation-scoped, the owner mapping is not
applied, and the module load reports the mismatch. `GameStatus` is the contribution record; the
platform projects it to `LauncherGameView`
for a surface, so a GUI never binds to a game's internal naming. The platform vocabulary (subject kinds) is host-owned and stays trusted
even when the module's plugins are admitted at `Unsigned` under permissive trust.

`GameStatus.SelectedIdentity` names the selected account or game-owned offline profile with a
stable kind, id and display name; `SelectedAccountId` remains for account-only consumers.
`GameStatus.NextCommand` is the exact CLI route plus arguments, and the projected
`LauncherGameView.Next` string is its shell rendering. A game that cannot name an exact command
leaves `NextCommand` null and keeps the prose `Next` for the compatibility field.

Account and share contributions are collected during registration, then applied to the seeded
`AccountProviderRegistry` and `ShareGameRegistry` only after the whole load succeeds. A failed
install validation therefore never mutates the live composition. Duplicate provider or game ids are
reported by the loader and by conformance.

Host-owned provider registries use `ProviderRegistry<TKey,TProvider>`. A direct registration
(`Register`/`Add`/`AddSource`/`AddJoiner`) stays void for compatibility; the `*WithOwner` forms
return a `ProviderRegistration` handle. A module generation can track the handle and remove exactly
its entry on unload; an old handle never removes a later replacement with the same id. Duplicate
policy, priority order, revision/change events and `ProviderConflict` diagnostics are part of the
same type. A registration also implements `IPluginAttachment`, so a plugin can attach it with
`IActivationContext.Attach`: deactivation or a failed activation suspends the entry (readers see no
provider) and the next successful activation resumes the same instance. The host never disposes an
attachment; generation unload remains the disposal path, and a stale handle ignores both calls.

A plugin declares an extension point with `DefineExtensionPoint` and contributes statically during
`Configure`. A `WireMode.Serializable` point may only be resolved from those static declarations,
and a runtime `IActivationContext.Contribute` call on it is refused with a `wire-runtime` verdict;
a point that accepts runtime values declares `WireMode.InProcessOnly`. `OnConflict.AskUser` asks through the active
prompt in an interactive CLI/daemon run; a non-interactive run answers nothing, so the slot yields
no candidate rather than choosing one on the user's behalf.

### Contract extension points

The additive contract lane lets a module define and contribute arbitrary contract points without a
host allowlist of point or operation ids. The types live in `Re.Abi` and are reachable through the
thin SDK:

```csharp
builder.DefineExtensionPoint(
    new ExtensionPointContractDeclaration(
        new ExtensionPointContract(new ExtensionPointId("acme/extensions@1"),
            "acme/extension-contract@1", Version: 1, Digest: "sha256-..."),
        ["plan", "echo"]),
    new ExtensionPointPolicy(
        Cardinality.Many,
        Ordering.Priority,
        OnConflict.AllHonored,
        MinimumTrust: TrustLevel.Unsigned,
        Wire: WireMode.Serializable));

builder.Contribute(
    new ExtensionPointId("acme/extensions@1"),
    new ExtensionContractContribution(
        """{"name":"acme.planner"}""",
        async (operation, requestJson, ct) =>
            ExtensionOperationReply.Success(replyJson)),
    new ContributionMeta(Priority: 10, Description: "Acme planner") { Id = "planner" });
```

- `ExtensionPointContract` carries point id, contract id, version and optional digest;
  declaration carries the bounded operation list (1..32 operations). `ExtensionContractContribution`
  carries a strict JSON object descriptor and an `ExtensionOperationHandler` receiving bounded
  strict UTF-8 JSON request bytes and returning `ExtensionOperationReply` with bounded strict JSON
  (or a stable bounded error code). No live object, callback or ambient handle crosses the call.
- The host broker (`Re.Host`) owns cardinality, ordering, priority, conflict, minimum trust,
  ownership and status verdicts; stable contribution ids are `<pluginId>/<localKey>` from
  `ContributionMeta.Id`. Consumers use `IExtensionContractRuntime` (`Resolve`, `TryResolve`,
  `InvokeAsync(point, contributionId, operation, requestBytes, ct)`) and inspect
  `IExtensionContractPoint` (`Contract`, `Operations`, `Contributions`, `Status`, `Verdicts`,
  `TryGetSingle`). Both in-process and guest modules receive a runtime implementation through
  `ModuleServices`/`builder.Services`; a guest consumer's calls are mediated as
  `extension.resolve`/`extension.invoke`, and a guest provider contribution is replayed as a
  host-owned proxy that dispatches a fresh confined worker per operation with the current outer
  dispatch consent forwarded (never minted by guest code).
- Host path scope for provider file exchange: when a guest consumer invokes an in-process
  provider, the host enters an `ExtensionOperationScope` for the handler call. Provider handlers
  read `ExtensionOperationScope.Current` (null for trusted in-process callers) and resolve file or
  directory arguments through `ResolveReadableFile`, `ResolveReadableDirectory`,
  `ResolveWritableFile` or `ResolveWritableDirectory`; the host confines each resolved path to the
  calling guest module's granted read/write roots and rejects relative paths and symlink escapes.
  Large or binary payloads stay on disk; JSON carries paths and bounded metadata only. A guest
  provider should use host-mediated file seams instead of expecting the host scope.
- Bounds: descriptors <=16 KiB, operation request/reply <=48 KiB, host-call envelope <=64 KiB,
  duplicate-property and depth/count validation. ContractGen schema v2 accepts optional
  `extensionPoints` declarations and generates typed provider/client adapters with payload validation
  for their named operations; the generic runtime still carries bounded opaque strict JSON for
  operations without a generated schema. The `sandbox.grants.json` `exports` noun remains a
  declaration surface, not generic contract enforcement. Schema v2 `extensionPoints` entries bind
  one point id/contract id/version/optional digest to a non-empty operation-name map; each mapped
  schema operation must exist in the same schema and its input/output limits cannot exceed the
  extension-lane 48 KiB request/reply bounds:

  ```json
  {
    "schemaVersion": 2,
    "extensionPoints": [
      {
        "point": "acme/planner@1",
        "contract": "acme/planner.contract@1",
        "version": 1,
        "digest": "sha256-...",
        "operations": { "plan": "acme/planner.plan@1" }
      }
    ]
  }
  ```

  `Re.ContractGen generate` emits `ContractExtensionPoints.g.cs` with per-point `Handler` (adapting
  `IContractHandler` to `ExtensionOperationHandler`) and `Client` (calling
  `IExtensionContractRuntime`) adapters using `ContractValidator` for named operations; schema v1
  rejects `extensionPoints`. See
  `tools/Re.ContractGen/samples/catalog-extension-points.schema.json`.
- Legacy CLR generic extension points (`DefineExtensionPoint<T>` / `Contribute<T>`) remain
  in-process only. Guest registration rejects a legacy CLR extension point with
  `guest.legacy-extension-point`; guest modules must use the contract lane.

### Generic platform seams

- **Launch arguments.** `ApplicationLaunchRequest` carries optional bounded `Arguments`
  (<=256 entries, <=4096 chars each, no control characters), forwarded through the host
  `LaunchWorkflow` and still bound to the approved preview/consent plan.
- **External handoff.** `IExternalHandoff.HandoffAsync(ExternalHandoffRequest, ct)` is a typed,
  host-owned seam for launching declared store apps and external URIs. `ExternalHandoffRequest`
  carries `Target`, optional `Arguments` (refused for URI handoffs), optional lower-case `Scheme`
  and optional `Name` matching a declared `sandbox.grants.json` `launchables` grant;
  `ExternalHandoffResult` reports `Started`, `ErrorCode`, `Error` and optional `ProcessId`.
  `ExternalHandoffTargets` defines `store-app`, `external-uri`, `game` and `tool`. In-process
  modules receive `LocalExternalHandoff` (no PATH search; absolute or host-allowlisted regular
  executables; blocked local/file/network URI schemes); guest modules receive a host proxy that
  enforces declared launchables and one-shot per-dispatch process consent.
- **Selected files.** `ISelectedFileAccess` is a host-owned seam for exact user-selected paths:
  `StageInputAsync(SelectedFileStageRequest(sourcePath, destinationRoot), ct)` copies one regular
  host file into a fresh private path under a module-writable root and returns `StagedSelectedFile`
  (`Path`, `Bytes`, `Sha256`); `ExportOutputAsync(SelectedFileExportRequest(sourcePath,
  destinationPath, Replace), ct)` copies one guest regular file to an exact selected destination
  and returns `ExportedSelectedFile` (`Path`, `Bytes`). Bounds: 2 GiB per file, absolute paths, no
  symlinks/special files, exact normalized path matching and no parent/child widening. In guest
  dispatch, host consent is derived from `ParamControl.File`/`Directory` parameters; write consent
  additionally requires `ParamEffect.Write` or `ParamEffect.Delete` on that parameter. Paths must
  be fully qualified for guest consent (relative CLI paths are not covered). Directory import
  staging remains `IImportStaging`.
- **HTTP credential grants.** `sandbox.grants.json` `credentials[]` with `usage: "http"` requires
  `header` (HTTP token header, excluding transport/framing and `Content-*` headers) and `setting`
  (host deployment setting name), with optional printable-ASCII `prefix` (for example
  `"Bearer "`). The `setting` must be declared in the manifest's `settings` and must be
  secret-looking (`*_TOKEN`, `*_SECRET`, `*_PASSWORD`, `*_API_KEY`, `*_KEY`, etc.;
  `*_PUBLIC_KEY` and non-secret names are rejected). The host resolves the value from its own
  `RELIB_*`/`RL_*` configuration at guest session creation; missing required values, invalid
  values, unknown origins or overlapping same-header bindings fail closed, while `optional: true`
  skips a missing value. The secret never enters the guest bootstrap, configuration, environment,
  request JSON, logs or replies. On each `http.request` and redirect hop the host injects
  `prefix + value` only for the matching granted origin/path, and refuses a guest-supplied header
  with the same name case-insensitively before any network call. `usage: "launch"` and
  `usage: "tool"` credential grants are still unsupported (no injection path; required ones are
  refused by the plan, optional ones skipped), and `header`/`prefix`/`setting` are allowed only for
  `usage: "http"`.
- **Account launch materials.** `IAccountLaunchWorkflow.LaunchAsync(ApplicationLaunchRequest,
  AccountLaunchMaterialRequest, ct)` in `Re.Application.Launching` (the host application assembly
  that game modules using launch workflows already reference; the thin SDK does not bundle it)
  binds account-derived material to one launch. `AccountLaunchMaterialRequest(accountId, capability, parameters?, placeholders?)`
  is bounded (account id <=256, capability <=128, up to 16 parameters <=1024 chars, up to 32
  distinct placeholders <=128 chars with no whitespace/control). Secret materials must each have a
  mapped placeholder; requested missing material fails (`session-material-missing`), unmapped
  secret material fails (`session-material-unmapped`), and placeholder keys must be distinct.
  `AccountSessionValue` defaults to `Secret: true`; a provider must explicitly mark a value
  `Secret: false` for it to be safe public metadata. The host acquires the session material,
  injects `LaunchSecretMaterial` placeholders at the process boundary, returns
  `AccountLaunchResult(Launch, VisibleValues)` containing only explicitly non-secret facts, and
  disposes the lease after success, refusal, preview or exception. In-process modules receive the
  host implementation; guest modules receive a host proxy (`launch.workflow.account-launch`) that
  requires the account to be selected/authorized for the guest, the capability to be declared in
  manifest `capabilities`, broker support and one-shot launch dispatch consent for `AllowLaunch`.
  Direct guest `IAccountSessionBroker.AcquireAsync`/`AcquireMaterialAsync`/`ReadAccessTokenAsync`
  calls remain refused. Account provider contributions (`accountProvider`) remain unsupported in
  guests.
- **Guest contribution support.** Supported guest contribution families are commands, game/status
  providers, doctor probes, content-sort, share, netplay, server-browser (including join), launch
  extensions, plugin attachments, vocabulary, fixed plugin exports and generic contract extension
  points. Unsupported families recorded and left unavailable: `accountProvider`, `storeIntegration`,
  `daemonHandler`. Large share payloads and documents use host-owned chunked blob staging under the
  unchanged 48 KiB inner request and 64 KiB host-call envelopes; guest share apply receives
  host-derived one-shot dispatch consent only for declared source prefixes and launchables needed
  by the approved apply.

### Package components

A module package may carry privileged helper assemblies inside its own signed archive without
creating another module id, registry entry, dependency or version. Put a bounded `components.json`
beside `module.json`:

```json
{
  "schemaVersion": 1,
  "components": [
    {
      "id": "drg-codec",
      "assembly": "Re.Module.DrgCodec.dll",
      "entry": "Re.Module.DrgCodec.DrgCodecModule",
      "placement": "host-trusted"
    }
  ]
}
```

Up to 8 components are accepted. Each id is unique, each assembly is a safe relative path distinct
from `module.json`/`components.json`, and each entry must be a constructible `ILauncherModule` whose
`Id` equals the component id and whose `Groups` is empty. Signature version 6 covers
`components.json` and every component assembly as ordinary package files. The parent module's
loader loads `host-trusted` components in the host process on the same builder and lets them add
plugins (contract points/exports) and account providers; they cannot register games, commands or
other providers. Publisher
packages declaring host-trusted components require a valid per-module unsandboxed grant; official
trusted packages carry them automatically. `force-guest` refuses/skips host-trusted components and
never falls back to in-process execution. Use components for game-specific privileged helpers
that are required by the game (for example DRG's `drg-codec` and Hytale/SS14's
`accounts.hytale`/`accounts.ss14` providers); publish a separate module for an
independent optional provider such as DRG Mint, which contributes through a public contract
without modifying the game source.

### Per-module unsandboxed opt-in

The typed application API (`IModulesApi`) exposes the dangerous, explicit exception to guest
placement: `PlanModuleUnsandboxedGrantAsync(moduleId)`,
`GrantModuleUnsandboxedAsync(moduleId, ConsentGrant, idempotencyKey?, ct)`,
`PlanModuleUnsandboxedRevokeAsync(moduleId)` and
`RevokeModuleUnsandboxedAsync(moduleId, ConsentGrant, idempotencyKey?, ct)`. Plans expose
`ModuleUnsandboxedPlanView` (action, module identity/version, descriptor/tree/package digests,
assembly, verification/signer evidence, platform RID, profile scope, placement policy/role/
placement, grant state/id/expiry, `CanApply`, refusal code/message, risks, warnings, effects,
plan id/hash). Mutation requires a `ConsentGrant` whose plan id/hash match the reviewed plan and
whose `Granted` list includes both `EffectKind.Write` and `EffectKind.Execute`; the plan is
re-planned under the exclusive lock and a stale plan refused. The durable grant is profile-scoped
in the product store, bound to the exact module identity, and any update/identity/signer/platform/
profile change invalidates it. `force-guest` ignores grants and fails closed; malformed store rows
fail closed; revocation keeps an audited tombstone; no automatic fallback occurs on guest failure.
`rl module unsandboxed plan|grant|revoke` is the CLI surface; the desktop Modules screen plans,
grants and revokes with reviewed plan facts, raw plan and exact plan-hash acknowledgement. An
unsandboxed in-process module has full launcher-user rights; a signature is admission control, not
a sandbox.

### Content and save capabilities

A game's one `IGameStatus` contribution may also implement `IContentGame`, `IContentApply` and/or
`ISaveGame`. They are optional capabilities on the same object, not a second registration: the
platform discovers them by type from `IGameStatusRegistry.ListAsync`, so a game keeps one identity
and one lifecycle.

- `GameStatus.Targets` is the canonical workspace list: instances, named profiles and global
  states, with `GameTargetKind`, `GameTargetIsolation` and `GameTargetRules`. A legacy module's
  `Instances` rows are projected by the platform, but new modules publish `Targets` explicitly.
  `IGameTargetSwitch` is the optional activation rule; `rl targets list|use` is the neutral
  surface. Sharing, content, saves and launch use the same ids.
- `IContentGame` returns `ContentProfile` records (installed entries, version policy and declared
  source prefixes), searches a catalog, and resolves a `ContentPlanRequest` into exact
  `ContentPackage` records. Resolution is a preview. `rl content list|search|plan` is the neutral
  read surface. `ContentProfile.InstanceId` is a `GameTarget.Id`.
- `IContentApply` applies the same selection shape after explicit consent. The platform refuses
  `rl content install` without `--yes`, passes `--allow-download` as the network grant, and hands
  the game a neutral `ContentApplyRequest`; the game must refuse before any effect when a required
  grant is absent and must return the exact applied closure in `ContentApplyResult`. A game that
  cannot mutate content simply does not implement it, and the platform returns
  `content.no-apply`. A game-specific install command may remain as an advanced surface over the
  same service. `ContentApplyResult.NextCommand` carries the exact continuation when the game has
  one; `ToCommandLine()` renders it for a text surface and the legacy `Next` string stays for
  compatibility.
- A game with one install and no platform instance model uses `ContentInstanceIds.Single` as its
  profile id. A game with profiles or platform instances uses the id it already owns, so
  `--instance` never asks the platform to guess.
- `ContentApplyStages` names the shared progress tokens (`resolve`, `download`, `write`, `verify`,
  `complete`). A game may add its own token, but the first-party apply paths use these for a
  neutral progress surface.
- `IContentEdit` mutates the content a game already lists: enabling or disabling entries,
  writing an explicit order, and running the game's own sort. It declares a `ContentEditView` of what
  it really performs, and the platform stamps that into every `ContentProfile` it returns as
  `edit`, so a surface renders only the affordances the game supports. Each method returns the
  profile as it stands after the write; a method the game does not declare must throw
  `ContentCapabilityException(ContentErrorCodes.EditUnsupported, ...)` rather than no-op, and a
  request without `Confirmed` is `ContentErrorCodes.ConsentRequired`. `ContentEntry.Order` is the
  zero-based position in the active sequence; `ContentProfile.Conflicts` and `.Warnings` describe
  the installed set, not a preview. `rl content show|enable|disable|order|sort` is the neutral
  surface, and a game that cannot mutate content simply does not implement the interface.
- `IGameUpdate` updates the game **install**, not its content: no mod, no pack. It answers
  `CheckAsync` with the installed and available client versions and `ApplyAsync` performs the
  game-owned write. `Mandatory` is the ecosystem's rule, not a string comparison: a server that
  refuses any other client, or an official launcher that updates before it starts the game. It is
  the only reason a launch may be blocked before the client starts. When the game's own launcher
  owns the patch transport, `GameUpdateCheck.ExternalCommand` names the exact command that performs
  it and `ApplyAsync` refuses with `game-update.not-owned` instead of pretending to update.
- `IGameVerify` checks the files the game declares and repairs only what verification found, never
  moving the install to another version. Verification is read-only and never reaches the network;
  repair fetches only with `AllowDownload`. A game that cannot declare its own files does not
  implement it.
- `IGameUpdateGate.PrepareLaunchAsync` is the seam a launch path calls for a game whose version must
  match its server. It blocks only on a mandatory update that is still available and returns the
  exact fixing command in `Next`; an adapter failure becomes a `Warning`, never a failed launch.
- `IGameVersions` answers "which versions can this game install", separate from "is the install
  current". A game that offers every historical build and one that offers exactly one use the same
  list; an empty list is honest, a fabricated row is not. `rl game versions list` and
  `rl game update apply --install-version` are the neutral surfaces, and a game that cannot provide the
  requested version refuses with `game-update.version-unsupported`.
- `IGameLaunchGate.PrepareLaunchAsync` composes the content policy and the mandatory install check
  into one `LaunchGateDecision`. A game's play path calls it once before starting a process or a
  Steam handoff; a preview without `--allow-launch` does not call it. Content failures are warnings
  and only a mandatory install update blocks. `GameUpdateSettingKeys.Strict` turns a failed
  mandatory check into a block for games that declare `IGameUpdate.RequiresCurrentVersion`; the
  default stays fail-open so an unreachable update source never strands a player. The CLI provides
  the gate to every official game module and the recipes runtime; `LaunchWorkflow` does not call it
  on the module's behalf.
- `GameVerifyResult.ChecksKind` names what `Checked` counted (`files`, `presence`, `manifest`).
  Two games' counts are not comparable, so a surface shows the token instead of summing numbers.
- `rl game update list|check|apply` and `rl game verify|repair` are the neutral surfaces. Content
  updates stay on `rl content update ...`; the two capabilities are deliberately separate because
  one writes mods and the other writes the client.

- `ISaveGame` returns `SaveSet` records: absolute roots, stable root ids, exclusions and a
  retention count. `SaveSnapshotWorkflow` owns capture, the content-addressed `SaveSnapshot`
  manifest, confirmation, the automatic safety snapshot, retention and restore confinement.
  `rl saves list|create|restore|delete` is the neutral surface. A game never stores its own
  snapshot manifest component; `platform/save-snapshot` is registered once by the platform.

A game may also implement `IBackupGame` on the same object. It returns `BackupSet` records:
an absolute root, stable set id, and `BackupItem` classifications (`Metadata`, `LocalContent`,
`RemoteContent`, `Excluded`). The platform owns archive paths, traversal, digest verification and
`backup-manifest.json`; the game only states which bytes are local, reproducible from a pinned
publisher artifact, or deliberately excluded. `RemoteContent` must name a locator and a SHA-256.
After the platform restores bundled files, it calls `IBackupGame.RestoreAsync` with the current
item paths. The game re-fetches only remote items, verifies the manifest SHA-256, and repairs any
game metadata whose archived bytes differ from its recorded hash. A non-empty failure list is a
failed restore. `rl backup restore` owns archive verification, staging, atomic apply and the pending
`product.db.restore`; the game never copies bundled items again. A recipe bundles metadata and local
content and records remote artifacts; `--mode files` copies the remote bytes too. A game status
without `IBackupGame` is recorded as an incomplete archive with a named omission; the platform never guesses that game's files. A catalog card owned by an external store implements `IExternalStoreGame`; its omission is listed without marking the launcher's own archive incomplete.

Both kinds of capability are additive: a game with no content model, save model or backup rules
simply does not implement them. An implementation is trusted startup code, exactly like every
other module extension.

The host publishes `IContentReferences` as a module service. It lists every blob token a durable
save snapshot still names; a game's content-store collector must union that set with its own
reachable addresses before deleting, or it can reclaim a restore point no instance currently
materializes.

### Diagnostics capability

A game's `IGameStatus` contribution may also implement `IDiagnostics`. It declares the exact log,
crash and system files one instance may read (`DiagnosticSource` with an absolute path), then returns
stable `DiagnosticFinding` records. The platform's `DiagnosticsWorkflow` discovers the capability
through the same registry, validates the source paths, clamps the tail, deduplicates findings by
code and caps the report; it never invents a path or a rule. `rl diagnose --game <id> --instance
<id>` is the neutral surface, and `--strict` exits non-zero when an error finding exists.

Game adapters must bound every read and redact credentials. A diagnostic run never writes, launches
or reaches the network.

### Captures capability

A game's `IGameStatus` contribution may also implement `ICaptureSource`. It declares one or more
`CaptureRoot` records: a stable root id, the instance the root belongs to, an absolute directory,
the suffixes the game writes, and `image` or `video` as the media kind. The platform validates the
declaration, scans only declared suffixes, skips reparse points and bounds both visited files and
returned rows. It reads file metadata only; image and video bytes are never decoded.

`rl captures list` is newest first and accepts `--game`, `--instance`, `--source` and `--limit`.
`rl captures open <id>` hands the local file to the operating system, while `--path` prints the
resolved path for headless sessions. `rl captures share <id> --to DIR` copies the capture into a
person-chosen directory, never overwriting the original or an existing destination. A game without
captures does not implement the interface; no second game registration is needed.

### Update policy capability

A game may implement `IContentUpdate` on its `IGameStatus` contribution when it owns content it can
move. The capability mutates content, never the install, so the platform's `ContentUpdateWorkflow` admits a
game with `GameCapabilities.ManagesInstall` or `GameCapabilities.HasMods`; a store-owned game
therefore schedules its own mod updates while Steam keeps the binary. `CheckAsync` must be a
read-only comparison against the game's own source; `ApplyAsync` must reuse the game's existing
governed mutation. A game whose store publishes no installed-vs-latest pair reports
`Available = false` and names the explicit refresh command instead of claiming an update is due.
The workflow reads the durable per-game policy and runs `IContentUpdateGate` before a launch. Modes are
`manual`, `on-launch`, `always` and `high-priority`; a window is local `HH:mm-HH:mm` and may wrap
midnight. The global `updates.max-concurrency` cap bounds one `rl content update run`.

```bash
rl content update list [--game ID] [--check]
rl content update policy ID [--mode MODE] [--window HH:mm-HH:mm|none]
rl content update apply ID [--instance ID] --yes
rl content update run [--game ID] --yes
```

The daemon evaluates `always` and `high-priority` one minute after startup and then every six
hours; `on-launch` remains on the game's launch path. The explicit `rl content update run` is an immediate
evaluation of the same due policy. A failed check or apply is a warning at launch, not a launch
blocker. External stores never expose this capability; their own updater remains authoritative.

### Party invite sources

The host seeds a `PartyInviteRegistry`; the netplay module adds its `IPartyInviteSource` and
`IPartyJoinService`, and a social provider reads the current `ActivePartyInvite` without referencing
netplay. An invite carries the `RLPARTY1` code, game id and expiry; party size is optional because a
provider that cannot observe peers must not invent one. A join is always explicit: a provider may
forward a code to the shared joiner only after the caller confirms it.

### Netplay adapters

A game module can contribute an `INetplayGame` to the host-seeded `NetplayGameRegistry` during
`Register`; the loader withdraws it when that module generation unloads. Naming the owning plugin
makes the adapter disappear while that plugin is disabled and return on re-enable:

```csharp
var adapter = services.Require<NetplayGameRegistry>()
    .RegisterWithOwner(new MyGameNetplayAdapter(/* game services */));
builder.Attach(MyProductPlugin.Id, adapter);
```

An attachment whose plugin id is not declared by the same module is ignored with a module load
error; the module generation still owns the handle for disposal. The optional `netplay` provider consumes the registry at command time, so either module may load
first. `DiscoverHostAsync` returns the local port a running game exposed for co-op; the provider
uses it when `rl party host` is invoked without a port. `LaunchJoinAsync` receives the local proxy
host and port and launches the guest through the game's own supervised launch path. A game adapter
is never a tunnel implementation; the provider owns the sidecar, invite and process lifecycle.

## Test host

`Re.Module.Testing` is the canonical test host for a module. It builds the real `PluginHost`, the
real `ReCliApplication` parser/dispatcher, and an in-memory platform boundary. It is not a second
launcher and it is not a sandbox. It ships as a package beside the SDK; the package carries the
small set of CLI and test-host assemblies the SDK does not bundle, and depends on `Re.Module.Sdk`.
A package-only test project adds one `PackageReference`:

```xml
<PackageReference Include="Re.Module.Testing" Version="0.1.0-pre" />
```

```csharp
using Re.Module.Testing;

await using var host = await ModuleTestHost.StartAsync(new AcmeModule());
host.Commands.Should().ContainSingle()
    .Which.Route.Should().Be("re.product/acme.hello");
host.Games.Should().ContainSingle().Which.Id.Should().Be("eco:acme");

var run = await host.RunAsync("acme", "hello", "world");
run.Succeeded.Should().BeTrue(run.StandardError);
```

`ModuleTestHostOptions` allows a module to supply shared `ModuleServices`, a prompt, progress,
machine-readable/prompt-bridge flags, deployment configuration and the `TrustLevel` assigned to
every contributed plugin. The defaults are deterministic: `InMemoryStore`, `InMemoryEvents`,
`InMemoryJobs`, `InMemorySecretVault`, a recording operation/game progress sink, a real
`IProcessSessions` under the host's temp root and a non-interactive `TestPrompt`.
A test that needs answers queues them with `AnswerConfirm`, `AnswerText`, `AnswerSecret` or
`AnswerSelection`; `TestHttpHandler`, `TestAccounts` and `TestProcessSessions` cover HTTP, account
and process seams without a real keyring or network. An
empty queue takes the declared default and never blocks.

The host seeds the platform services a game reads instead of calling `System.Environment`,
`Process` or `DateTime` directly: `IPlatformEnvironment`, `IHostInfo`, `IProcessQuery`,
`IJavaRuntimeProbe` and `TimeProvider` (plus `ProductPaths`, `KernelWorkspace`, `ReconciliationWorkflow`,
`LaunchWorkflow` and the play-time reader/writer `IPlayStats`/`IPlayTracker`). It also registers
the host-owned `PlatformVocabularyPlugin` at
`TrustLevel.Trusted`, so a module admitted at `TrustLevel.Unsigned` can still contribute subject
kinds and exercise a launch, which is the permissive-trust packaging case.

`rl module show <id>` reads the same manifest audit and returns the declared `contributes.games`
without loading the assembly. `rl module list --health` adds the load state and every plugin's
activation state observed by the current process, attributed to the module that registered it.
It also reports refused extension-point verdicts (trust, conflict, misconfiguration or an unknown
point) under the contributing module; honored and superseded contributions stay quiet. Provider
registries contribute their duplicate decisions as named conflict rows, so a first-wins collision
is visible instead of silently leaving the first provider in place.

Use the host for the module's own acceptance suite as well as the generated happy path: it exposes
the live `Host`, command declarations, `Games`, doctor probes, claimed daemon kinds, and the seeded
`AccountProviders` and `ShareGames` registries.
It does not exercise durable SQLite, a real JVM, Steam, a terminal or a network.

### Pinned archives

`PinnedArchiveHarness` runs an installer or FOMOD planner only after the fixture archive matches a
recorded SHA-256. It uses the real `ContentArchiveInstaller`/`ContentFomodPlanner`; no network or
game install is involved.

```csharp
var archive = new PinnedArchive("fixtures/mod.zip", "<64-hex>");
var plan = await PinnedArchiveHarness.PlanAsync(
    installer, archive, "main", mappings, choices);
var fomod = await PinnedArchiveHarness.PlanFomodAsync(
    archive, gameVersion: "1.20", choices);
```

A digest mismatch, a missing archive and an apply request naming another archive are typed
`PinnedArchiveException` refusals, so a stale fixture fails before the module sees its bytes.

## Scaffold

```bash
rl module new Acme.Game --output ~/src
```

The default `--template game` writes `<Name>.csproj`, `module.json`, the module class, a README,
an `AGENTS.md` authoring contract and a test project under `tests/<Name>.Tests`. The scaffold
deliberately ships **without** `sandbox.grants.json`: under the default policy the new module runs
in-process with the full `IModuleConfiguration` API and no sandbox approval. Add signed grants
later only when opting into guest placement and acceptance. The module project also carries the
build-only `Re.Module.Analyzers` reference (a package normally, the sibling project with
`--contracts-project`), so `ROOK1001`, `ROOK1002`, `ROOK1010` and `ROOK0001` fail the first build.

The manifest is schema 5, package format 2 and signature version 6, claims `kind: "game"`, derives
the command root from the module id (so two `Vendor.Game` scaffolds do not both claim `game`), and
declares `contributes.games` with `eco:<id>` matching `GameStatus.Id`.

Use `--template extension` for an account provider, store/library provider or another shared
capability. The extension manifest has `kind: "extension"`, no `contributes.games`, no game status,
and the same conformance and host-test shape. It has the full `IModuleConfiguration` surface
in-process, including `AddAccountProvider`, `AddStoreIntegration` and `AddDaemonHandler`; do not add
`sandbox.grants.json` for those in-process-only families. The extension scaffold also emits a bounded
`<Stem>Contract.cs` sample declaring and contributing a contract extension point, plus a host test
that resolves and invokes it through `IExtensionContractRuntime`:

```bash
rl module new Acme.Plugin --output ~/src --template extension
``` The generated tests start
with `ModuleConformance.Inspect`; when `Re.Module.Testing` is supplied or inferred, they also load
the module through the real test host and run one command. The command refuses an existing target
instead of merging into it.

A local contracts project has its test host beside it in the SDK checkout, so
`--contracts-project` infers `Re.Module.Testing` automatically:

```bash
rl module new Acme.Game --output /tmp \
  --contracts-project ./src/Re.Module.Contracts
```

Both project paths may name the project file or its directory. An explicit `--testing-project` or
`--testing-version` wins over inference; a package version keeps the scaffold package-only.

A source CLI detects the checkout it runs from and uses local project references automatically, so
`rl module new Acme.Game` works inside the workspace without flags. An installed release has no
checkout: it finds `sdk-feed/` beside the launcher, writes a generated `nuget.config` pointing at
that feed, and keeps the package path. `Re.Module.Contracts 0.1.0-pre` and the other SDK packages
are published on nuget.org; the bundled feed remains the offline fallback for an installed
pre-release. `scripts/check-sdk-template.sh` proves the
bundled feed path;
`scripts/check-module-template.sh` proves the detected project path, publishes the module, and runs
`rl module verify` before installing and executing it.
`gate.sh` runs both on every full gate. The generated tree deliberately keeps the module and its
tests separate; the module project excludes `tests/**/*.cs` so test code cannot be compiled into the
published module.

Check and package the tree through the launcher:

```bash
rl module check Acme.Game --tests --load
rl module pack Acme.Game --key publisher.pem
rl module verify Acme.Game/artifacts/modules/acme-game-1.0.0.tar.gz \
  --trust-key publisher-public.pem --trust-mode pinned
```

`check` is the source gate; `pack` strips host-owned assemblies, writes `provenance.json`, signs
version 4 and writes the archive; `verify` is the consumer gate.

## Manifest

Every manifest must declare exact schema 5 (the required identity fields `schemaVersion`, `id`,
`assembly` and `entry` are mandatory); schema 1–4 documents are refused.

```json
{
  "schemaVersion": 5,
  "packageFormat": 2,
  "id": "external-sample",
  "version": "0.1.0-pre",
  "assembly": "Re.Sample.ExternalModule.dll",
  "entry": "Re.Sample.ExternalModule.ExternalModule",
  "minHostApi": 5
}
```

The extended schema is optional; `platforms` restricts the host where the module may load:

```json
{
  "schemaVersion": 5,
  "packageFormat": 2,
  "kind": "game",
  "distribution": "bundled",
  "execution": "in-process",
  "id": "external-sample",
  "version": "0.1.0-pre",
  "assembly": "Re.Sample.ExternalModule.dll",
  "entry": "Re.Sample.ExternalModule.ExternalModule",
  "after": [],
  "minHostApi": 5,
  "permissions": ["network", "process"],
  "settings": ["RELIB_MY_CLIENT_ID"],
  "platforms": ["linux"],
  "capabilities": ["example:hello"],
  "sha256": "<64 lowercase hex chars>",
  "signature": "<base64 ECDSA v6 signature>",
  "signatureAlgorithm": "ecdsa-p256-sha256",
  "signatureVersion": 6,
  "files": [
    { "path": "Re.Sample.ExternalModule.dll", "sha256": "<64 lowercase hex chars>", "bytes": 12345 }
  ]
}
```

`minHostApi` is checked against `ModuleContract.Version`; a newer module is refused with a
diagnostic. `permissions` is currently advisory metadata: the loader records it, `module list`
surfaces it, and a deployment can review it, but the host does not enforce it. In-process
admission is still trusted startup code; a guest module is constrained by its approved
`sandbox.grants.json` and the host-call bridge, not by manifest `permissions`. Do not describe an
in-process module as sandboxed. Guest placement is selected by host policy, not by the grants
declaration.

`capabilities` is a schema-1 list of up to 32 lowercase `domain:name` tokens (for example
`minecraft:instances` or `accounts:provider`). It is descriptive metadata for surfaces that must
describe a module before running it: `module list` and `module audit` read it without loading the
assembly. It is **not** a general permission grant; the one host-enforced use is the guest
`IAccountLaunchWorkflow` seam, which refuses a requested account capability the module manifest did
not declare in `capabilities`. Signature version 3 or later binds the capability list, so changing
it requires re-signing.
An invalid or duplicate capability declaration is refused before assembly load.

Capabilities are not routing. Lazy composition is declared in
`contributes.commandRoots`: the loader composes every module naming `rl <root> ...` plus its
manifest dependency closure, and one admitted module must still register that root as a
`ModuleCommandGroup`. Platform roots always compose the full module set. The official platform
uses `share` for the sharing module and every `IShareGame` adapter, and `party` for the netplay
module, its game adapters and the account providers needed by `party join --launch`; a
third-party adapter must declare the matching root to be composed for that command.

`execution` accepts only `in-process` (or absent/empty). `isolated`, `ModuleExecution.Isolated`,
`RL_MODULE_WORKER` and the legacy self-hosted worker protocol are refused at the contract 5 cut;
there is no manifest execution label that claims to be a sandbox. Guest placement is a separate
host policy decision based on admission role, `sandbox.grants.json` and `modules.placement`:
modules with grants run in the guest when available, modules without grants and granted modules on
platforms without a guest runtime run in-process, and `modules.placement=in-process` disables the
guest sandbox for every admitted module. A replaced module binary is
picked up by the next command invocation. A running daemon drains command and operation sessions, loads a
fresh module generation, activates its plugins and services, then unloads the previous collectible
load context in the same process. The old generation and its private dependencies are therefore
released without a process restart; the daemon pid stays stable. A one-shot CLI process simply exits.

All modules in one generation share one load context. That is deliberate: a module can carry a
private library another module also uses, and both resolve one runtime type identity. The cost is
coupling: a module can see another module's types, and unload is all-or-nothing for the generation.
Do not rely on one module unloading while another from the same generation still runs.

`distribution` is `bundled` (the launcher archive) or `registry` (published separately through the
official registry); absent means bundled. It is descriptive packaging policy, not a trust level.
`kind` is `game` for a playable ecosystem and `extension` (or absent) for account providers, tools
and shared services. A game module must contribute one `IGameStatus` with `AddGame(...)` so the
overview can list it; the loader refuses a `kind: "game"` manifest that contributes none, and
`ModuleConformance.Inspect(module, kind: ModuleKind.Game)` fails with `game.no-presence`. An unknown
kind is refused before assembly load. It is a routing hint for surfaces, not a trust level: official
and community modules declare the same field, and `module list`/`module audit` report it as `kind`
so a surface can label a game without a game list.

Schema 3 adds an optional declarative catalog:

```json
"contributes": {
  "games": [
    { "id": "eco:example", "name": "Example", "storeIds": { "steam": "123" } }
  ],
  "commandRoots": ["example"]
}
```

The catalog is read by `module show`, the registry and the desktop without loading the assembly. If
a manifest declares games, the loader compares the exact id set with `AddGame(...)`: a missing,
undeclared or duplicate runtime game refuses the module. `storeIds`, `executable`, `roots` and
`tools` are descriptive metadata; they do not grant filesystem or process access.

`settings` is an allowlist, not a declaration of intent. The loader scopes
`ModuleOptions.Configuration` to exactly those names before calling `Configure`; absent or empty
means the module sees no deployment settings. Reading a name the manifest did not declare throws
`InvalidOperationException` from `ModuleOptions.Setting`, so a missing declaration fails at the
read instead of silently returning null. In a guest worker, secret-looking declared settings (for
example `*_TOKEN`, `*_SECRET`, `*_PASSWORD`, `*_API_KEY`, `*_KEY`) are withheld from the bootstrap
configuration and environment; an HTTP credential grant can reference such a setting only when the
host resolves it host-side. The module still reaches credentials only through its
activation-context `ISecretVault`, which refuses another plugin's reference. Neither mechanism
isolates process memory, environment reads or filesystem access; they remove accidental sharing,
not a malicious module.

## Compatibility policy

- Assembly contract: the pre-load PE reference must name `Re.Module.Contracts` major 5, and the
  post-load assembly stamp must equal `ModuleContract.Version` (5) exactly. Either mismatch is
  refused before the module type is constructed; rebuild against the current Contracts package.
  There is no binary fallback or negotiation.
- Manifest schema: this host accepts schema **5 only**. There is no missing-schema default and no
  legacy schema loader. Package format **2** and signature version **6** are exact; pre-cut
  packages, signatures and worker declarations are refused.
- Dependency graph: `requires` carries an id, an optional semantic version range and an optional
  flag. `after` and `afterOptional` normalize into the same dependency list. Only canonical
  descriptor signature v6 is accepted; versions 1–5 are refused.
- Host API: `minHostApi` is the minimum assembly API a module needs. Values below 1 or above
  `ModuleContract.Version` (5) are refused with a named diagnostic. Rebuilt in-tree modules declare
  5; the scaffold writes `minHostApi: 5`, schema 5 with `contributes.games`, package format 2 and
  package version `0.1.0-pre` by default. That package version is published; see [Scaffold](#scaffold).
- Fields: unknown manifest fields are rejected instead of ignored. Renaming or removing a field is
  a schema change, not a compatibility shim.
- Public API baselines cover `Re.Module.Contracts` and every bundled host assembly; this page does
  not claim a compatibility guarantee beyond the assembly stamp and the manifest rules above.

## Release and support

- `Re.Module.Contracts`, `Re.Module.Sdk`, `Re.Module.Testing` and the opt-in
  `Re.Module.Analyzers` are released together at the SDK package version;
  `ModuleContract.Version` is `5`.
- `.github/workflows/sdk-release.yml` runs the gate, packs all four packages and publishes them from an
  `sdk-vX.Y.Z` tag. It uses NuGet Trusted Publishing with the `NUGET_USER` secret and a policy for
  `rookstudio/rook` + `sdk-release.yml`; `NUGET_SOURCE` can point at a mirror or a staging feed.
- A module built against contract 5 may run on a host that speaks contract 5 and satisfies the
  manifest's `minHostApi`. A module built against an older contract is refused before load and
  must be rebuilt; the package version is not a runtime selector: the loader checks the PE
  reference, assembly stamp, manifest schema 5, package format 2 and v6 descriptor signature.
- A change to the module entry surface increments `ModuleContract.Version` and requires a module
  rebuild. A release that only adds host implementation behavior does not change that stamp.
- External authors should build against the published packages and use `ModuleConformance.Inspect`
  and `Re.Module.Testing`; both are package-only paths. Test against the oldest host line you
  promise to support, not only the newest checkout.

## Signing

The loader can verify an assembly digest and an ECDSA P-256/SHA-256 signature before it calls
`Assembly.LoadFromAssemblyPath`:

- `RL_MODULE_TRUST_MODE=permissive` (default) loads unsigned modules; a present digest or signature
  is still checked, so a tampered claim fails closed.
- `RL_MODULE_TRUST_MODE=pinned` requires every module to carry a matching digest and signature.
- `RL_MODULE_TRUST_KEY=/path/to/public.pem` supplies the trust anchor. A private-key PEM is refused.
- The launcher embeds the official registry and module anchors, so a default installation verifies
  the official registry and its packages. Registry and revocation fingerprints are in
  [`rook-registry/keys/README.md`](https://github.com/rookstudio/rook-registry/blob/main/keys/README.md);
  `rl module audit` reports the signer fingerprint recorded for a module. A custom key file replaces
  the embedded anchor.

The signature covers this exact UTF-8 text, with permissions sorted ordinally. Version 1 (or an
absent `signatureVersion`):

```text
<id>\n<version>\n<sha256>\n<minHostApi>\n<comma-joined permissions>\n
```

Version 2 appends the version line and one tab-separated line per covered file, ordered by
ordinal path:

```text
<id>\n<version>\n<sha256>\n<minHostApi>\n<comma-joined permissions>\n2\n<path>\t<sha256>\n...
```

Version 3 appends the declaration lines before the file lines; version 4 adds the normalized
`requires` lines after the game and command-root lines:

```text
<id>\n<version>\n<sha256>\n<minHostApi>\n<comma-joined permissions>\n3\n
<schemaVersion>\n<kind>\n<distribution>\n<assembly>\n<entry>\n<execution>\n
<contractVersion-or-empty>\n<after-joined>\n<afterOptional-joined>\n<sorted settings>\n<sorted capabilities>\n
<game>\t<id>\t<name>\t<store-id=value,...>\t<executable>\t<roots-joined>\t<tools-joined>\n (one per game, sorted by id)
commandRoot\t<root>\n (one per contributes.commandRoots entry, sorted)
requires\t<id>\t<range>\t<0-or-1>\n (version 4 only, one per requirement, sorted by id)
<path>\t<sha256>\n...
```

The current and only accepted signature is version **6**. It signs the domain-separated canonical
JSON descriptor (`rook.module.descriptor.v6\n`) emitted by the shared `ModuleDescriptorCanonical`
codec. It binds publisher, id, version, entry digest, host API, package format 2, declarations
(schema 5, kind, distribution, assembly, entry, execution, contract version, ordering, normalized
dependencies, settings, capabilities, platforms, games and command roots), targets, schema
references/digests, routes, exports/imports/scopes/limits, descriptor limits and every covered file
path, byte size and SHA-256. Every listed file path must be safe and relative, must resolve inside
the package and must match the declared size and digest. Every regular file except `module.json`
must be listed. Signature versions 1-5 (line-oriented text payloads), schema 1-4 manifests,
package formats other than 2 and absent signatures under pinned trust are refused.

Verification records `Unsigned`, `DigestOnly` or `Signed`; the legacy `SignedEntryOnly` label is
removed. A valid v6 signature over the complete file list and declarations records `Signed`.
`rl module list` and `module audit` report the verified evidence without loading module code; a
manifest that merely declares a signature is not labelled signed until its digest and signature
verify.

For a distributed module set, run the deployment with `RL_MODULE_TRUST_MODE=pinned` and a pinned
public key. A pinned launcher installs and starts only signed packages with exact v6 evidence. An
in-process module is still administrator-placed trusted code once admitted; signatures are
admission control, not a sandbox. Guest placement additionally requires the qualified Linux x86-64
runtime and a signed `sandbox.grants.json` declaration; it is selected by host placement policy,
not by the module.

A pinned deployment can point at a signed schema-2 per-domain revocation document with
`RL_MODULE_REVOCATIONS`. The canonical JSON document carries `domain`, `sequence`, `signer`,
`issuedAt`, `expiresAt` and entries `{id, version, sha256, reason}`; the ECDSA P-256/SHA-256
signature covers `rook.module.revocation.v2\n` plus the canonical unsigned JSON body emitted by
`ModuleRevocationV2`. The signer fingerprint must match the configured revocation anchor (or the
module trust set when no separate anchor is configured). Schema-1 line-oriented revocation lists
are refused. The loader matches id/version/digest before assembly admission; an id-only entry
revokes every version. A missing, unreadable, badly signed or expired-beyond-grace list refuses
pinned startup instead of silently skipping revocation. `RL_MODULE_REVOCATION_GRACE_DAYS` defaults
to 30 and bounds an offline cache; a list past `expiresAt + grace` is unusable. Per-domain
enrollments and durable revocation watermarks use the same canonical codec and `sandbox.revocation.*`
refusal vocabulary documented in [`module-sandbox.md`](module-sandbox.md).

### Revocation feed

Without a hand-configured file, `rl module audit`, `rl module verify` and `module registry install`
fetch the official signed list from
`https://raw.githubusercontent.com/rookstudio/rook-registry/registry/revocations.json`, with the
jsDelivr mirror of the same branch as fallback. `RL_MODULE_REVOCATIONS` still wins as a local path;
`RL_MODULE_REVOCATIONS_URL` replaces the default URL without adding a mirror. Startup and module
load never fetch the feed: a start that cannot reach the network keeps loading its installed
modules under the existing trust policy.

Transport is the registry transport: https-only, a bounded document size, and manual redirects with
a scheme re-check on every hop. The document must verify against the revocation anchor — the
current `RL_REVOCATION_TRUST_KEY` and its optional previous anchor, or the module trust set when no
separate revocation anchor is configured — before its entries are used; a tampered or unsigned feed
is refused, never accepted as "nothing revoked". The last verified document is cached at
`$XDG_CACHE_HOME/rook/revocations.json` for fifteen minutes, so repeated commands do not hit
the network. During an outage the cached copy is reused inside the offline grace; a 404 or an
unreachable host is a warning, not a failure, unless the trust mode is pinned and
`RL_MODULE_REVOCATIONS_URL` was set explicitly, in which case the command refuses when the list
cannot be verified or is stale beyond the grace.

The registry publishes the document from `rook-registry`:

```bash
cd rook-registry
./scripts/build-revocations.sh --key /secure/registry-private.pem
./scripts/release-registry.sh registry-v2026-12-07.1 --key /secure/registry-private.pem
```

`build-revocations.sh` writes an empty, signed `revocations.json` with `issuedAt`, `expiresAt` and
`revoked: []`; adding a withdrawal is a deliberate edit to the builder followed by re-signing.
`release-registry.sh` publishes the file to the registry branch when it exists; the `registry-v*`
tag workflow runs the same script with the repository signing secret. The same release also builds
signed `relays.json` and `relay-revocations.json` from `relays/source.json` and
`relays/revoked.json`. The private key never enters this repository, and the publish gate performs
no network fetch of its own.

`module install`, `update` and `rollback` append accepted manifests to
`<module-root>/.trust/modules.json` under a file lock. This history is audit evidence, not a grant:
a hand-copied digest or a signer change is a finding in `module audit`, but the signature is still
what admits code. The store is intentionally not consulted by the loader so corrupt local history
cannot brick an otherwise valid installation.

## Publishing checklist

- Build the module against `Re.Module.Contracts` (the thin `Re.Module.Sdk` authoring package)
  contract version 5; publish the package version and declare `minHostApi: 5`, `schemaVersion: 5`
  and `packageFormat: 2` in the manifest (the scaffold does all by default). Use
  `contributes.games` for a game catalog and `requires` for typed dependencies. Legacy schema 1–4
  manifests are refused.
- Run `ModuleConformance.Inspect` in CI and keep the report empty.
- Add an acceptance journey with fake external services; do not claim an untested real platform.
- Publish the module folder with `module.json`, its assembly and its private dependencies.
- Do not ship a second copy of a platform assembly; the host's loader shares the platform list.
  Run `scripts/check-module-provenance.sh --strip <publish-root>` after publishing a module set:
  it removes platform-contract copies, writes `provenance.json` beside each module and fails if two
  modules carry different bytes under the same shared assembly name. Game libraries such as
  `Re.Steam` and `Re.GameKit` stay module-local; when more than one module carries one, their bytes must agree.
  A module package can still include a shared assembly for a self-contained deployment; the
  provenance check makes the duplication and disagreement visible.
- For a redeployable package, ship `sha256`, `signature` and `signatureAlgorithm` and verify under
  `RL_MODULE_TRUST_MODE=pinned` before distributing it.

## Local distribution

`rl` exposes local package management; a successful install, update, rollback or removal is visible
to the next command invocation and asks a running daemon to reload its generation:

```bash
rl module list
rl --json module list
rl module audit
rl module verify ./Re.Sample.ExternalModule
rl module verify game-0.1.0-pre.tar.gz
rl module install ./Re.Sample.ExternalModule
rl module install game-0.1.0-pre.tar.gz
rl module install ./Re.Sample.ExternalModule --replace
rl module update game-0.1.0-pre.tar.gz
rl module registry update --all
rl module rollback external-sample
rl module remove external-sample --yes
rl module cache prune --dry-run
rl module cache prune --days 30 --keep 10 --yes
rl module lock
rl module restore
rl module restore --lock ./modules.lock.json
```

`rl module verify` unpacks a package, reads `module.json`, checks schema and host API
compatibility, the assembly digest, signature, revocation policy, assembly ABI, entry metadata,
declared dependencies and the file-tree digest, and never loads the assembly or calls module configuration.
Pass `--load` to request the same structural entry metadata check; no assembly is loaded or module
code executed. `install`, `update`, `rollback`, `registry install` and `registry update` stage
packages through the same data-only inspection before committing them. No package code executes
during a package mutation; the next launcher startup places an admitted module in-process or in
the guest runtime according to host placement policy, so a later deployment policy refusal
does not make the install execute it.

`rl module registry update ID` and `--all` resolve the newest signed offer for installed modules
whose manifest declares `distribution: registry`; they reuse the registry install path, so the
archive digest, trust policy and rollback point are the same. A module installed from a local
directory is skipped, a bundled module is never replaced, and an already-newest module is reported
without reinstalling. `--all` resolves every installed root against one shared version selection
and commits the whole plan as one journaled transaction; a cross-root conflict or any failed package
leaves the profile unchanged. A registry install or update writes a receipt under `.receipts/`
with the resolved dependency edges; `rl module audit` checks those
receipts and `rl module remove` refuses to break one. Every successful mutation refreshes
`modules.lock.json`; `rl module restore` downloads the exact archive URLs and SHA-256 values it
names, validates the set and commits one journaled transaction. A local archive keeps its absolute
path and digest and is restorable while it exists; a local directory install is recorded but cannot
be restored because it has no package archive. Registry downloads are rebuildable cache;
`rl module cache prune` deletes documents and archives older than `--days` while retaining the
newest `--keep` packages, and never touches installed modules, receipts or rollback backups.

Modules that store durable records receive `IStore`. The SQLite and in-memory implementations also
expose the optional `IStoreAtomic` capability for cross-process insert-if-absent and
read-modify-write; `ComponentStore` forwards it for plain entities but refuses component kinds on
the atomic path so their stored version is never bypassed. A repository should use it when more than
one process may write the same record; otherwise its own process-local gate cannot prevent two CLI
processes from racing.

A component whose stored version is older than the current `[Component]` version is quarantined by
default. `builder.Component<T>(oldJson => migratedJson)` opts into a semantic migration: the store
writes a durable migration intent, applies the callback to a clone, deserializes the result as `T`,
compare-and-swaps the row at the current version, and records `done`. A concurrent writer makes the
swap fail and the read retry against the new value; a crash after the intent is replayed by the next
read. A callback that returns null or throws leaves the old row untouched, records `failed`, and
quarantines the entity. A durable older-version quarantine is retried once the component declares a
migration or repair, so an upgrade can recover a row a previous release quarantined. Declaring
`Repair = true` remains the lighter option for additive shapes where the old JSON already
deserializes as the current type; it records the repair in `ComponentStore.Repairs`. `SilentRepair`
performs the same rewrite without recording a repair entry.

`module list` reports the writable root, the bundled roots, trust mode, revocation freshness,
trust-history state, each module's version/entry/assembly, verified trust evidence, declared
permissions and settings, origin (`bundled` or `user`), plus an explicit trusted-code warning.
`module audit` verifies every installed manifest's digest/signature against the same trust policy
without loading module code or calling module configuration; it reports the evidence (`unsigned`,
`digest-only`, `signed`, `revoked`), permissions, revocation and trust-history findings, and exits
non-zero on a finding. `install` accepts a directory or a `.zip`/`.tar`/`.tar.gz`/`.tgz` package
containing `module.json` at its root or inside one top-level directory. It stages the package,
inspects the manifest, trust policy, ABI, entry metadata, dependencies and file tree data-only, and
only then moves it under `<writable module root>/<id>`. Package code does not execute during the
mutation; the next startup places the admitted module according to host placement policy.
An existing target requires `--replace`; removal requires `--yes`. Both report the daemon reload when one is running.
A package that fails the manifest, contract, digest, signature, revocation, ABI or entry metadata
check leaves no installed target and cleans its staging directory.

`after` is a load-order and dependency edge, not just ordering: at startup a module whose named
dependency is neither installed nor supplied by the caller is reported and skipped, and modules
that depend on it are skipped for the same reason. It never loads partially. Removing a module that
others still name follows the same rule from the other side: the command refuses and lists the
dependents. Schema 2 `afterOptional` is only an ordering hint: a present id is placed first, an
absent id is ignored, and the module still loads. A cycle made of required or optional edges is
still reported.

The writable root defaults to `$XDG_DATA_HOME/rook/user-modules` (or
`$RL_MODULES` when set for development). Bundled modules load first and cannot be shadowed by a
user package: install/update/remove report that the launcher update owns them.

`update` requires the module to be installed and atomically replaces it; a failed validation leaves
the old directory untouched. `install --replace` and `update` retain the previous directory under
`<module root>/.backups/<id>/<timestamp>` (the newest three are kept). `rollback` validates the
newest retained directory with the same loader/trust policy before restoring it and retains the
previous current directory as another rollback point.

### Signed index and dependency ranges

A publisher can ship a signed local index instead of asking the user to name every package:

```json
{
  "schemaVersion": 1,
  "kind": "re.module-index",
  "issuedAt": "2026-11-27T00:00:00Z",
  "expiresAt": "2027-02-25T00:00:00Z",
  "modules": [
    {
      "id": "example.game",
      "version": "0.1.0-pre",
      "path": "packages/example.game-0.1.0-pre",
      "sha256": "<sha256 of that package's module.json>",
      "dependencies": [{ "id": "example.core", "range": "^1.4.0" }]
    }
  ],
  "signatureAlgorithm": "ecdsa-p256-sha256",
  "signature": "<base64 over the canonical text>"
}
```

`path` is relative to the index file. The canonical text is `kind`, schema, `issuedAt`,
`expiresAt`, then one tab-separated line per entry ordered by id/version:
`id	version	path	sha256	depId=range,...`. The signature uses the same pinned key as module
manifests. `sha256` covers `module.json`; the manifest's own digest covers the assembly.

`rl module index verify <index>` checks the signature, freshness, package manifest digests and every
range without loading an assembly. `rl module index install <id> --index <index> [--range '<range>']`
resolves the highest version in each range, stages the full dependency set, validates it through the
production loader, then moves it into place with the same backups and trust-history recording as a
directory install. A diamond is accepted only when one selected version satisfies every range.

Supported range tokens are `*`, exact `1.2.3`, comma/space-separated comparisons (`>=1.2.3 <2.0.0`),
`^1.2.3` (same major) and `~1.2.3` (same major/minor). Prerelease identifiers compare
semantically.

### Official registry

`rl module registry` is the discovery layer above the local package/index paths. It reads a signed
`re.module-registry-index` from `RL_REGISTRY`, `--registry`, or the configured default. The index
routes to independently published `re.module-registry` child documents, schema 3. A child offer may
carry an optional `triggers` list of closed discovery-suggestion tokens such as
`app-installed:steam`; the host's bounded local detector may match them to suggest an offer, but a
trigger never supplies a path or command and never authorizes installation or execution. Older
schema 1/2 child documents are refused without a migration shim:

```bash
rl module registry list
rl module registry install <game>
rl module registry install <game> --with <provider>
rl module registry verify --registry ./index.json
rl module registry check registries/acme --trust-key keys/acme-public.pem
```

The typed daemon application API also exposes a plan-first module install for official add-ons and signed third-party offers:
`IModulesApi.PlanModuleInstallAsync` resolves the signed registry offer and reports the applicable
`Network` (registry/inventory fetch), `Write` (content-addressed module store and receipts) and
`Execute` (in-process module activation) effects, while `InstallModuleAsync` validates the matching
consent grant, reuses the journaled management staging/commit path and reloads the daemon
generation. Installs accept only a module id plus optional version/range, never a local path or
arbitrary URL.
The same typed API exposes `IModulesApi.QueryApplicationInstallTriggersAsync`, returning a bounded,
ordinal-sorted snapshot of detected closed trigger tokens with its observation time and cache flag;
the host detector probes lazily only when queried or explicitly refreshed and never exposes paths,
commands or per-probe observations over the API.
The typed install path accepts signed registry offers for official add-ons and third-party modules
alike, commits them through the same journaled management path, reloads the generation and reports
`Activated` from the reloaded module observation. Host placement policy decides whether the
reloaded module runs in-process or in the guest: ungranted modules and granted modules without a
guest runtime run in-process, granted modules run in the guest when available, `in-process`
disables the guest for every module, and `force-guest` refuses ungranted packages. The dangerous
per-module unsandboxed grant (reviewed plan hash + explicit confirmation, bound to exact
identity/profile, ignored by `force-guest`) only changes a granted package from guest to
in-process outside `in-process`/`force-guest`. Official and third-party packages are both accepted
with or without grants; official packages without grants are accepted in transition in-process only
(not force-guest eligible).

`check` is the publisher gate, not an install: it validates every source entry against the exact
archive bytes, manifest, ABI, provenance and signature without loading module code. The official
registry release uses it with the official module key and refuses unsigned packages.

The default source is
`https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json`; when that host
fails the loader tries the jsDelivr mirror of the same branch. Both are plain static files and
neither uses the GitHub REST API, so discovery does not consume API quota. `--registry` and
`RL_REGISTRY` replace the default list.

Remote transport is https-only. The loader follows redirects manually and re-checks every hop, so
an http or non-https redirect target is refused. `file` and local paths are accepted for a local
index and package source; plain `http` is not a remote registry transport. An unsigned registry is
accepted under permissive trust, the default, and `module registry install` prints that warning;
under pinned trust it is refused. Each index and child document is cached separately for
five minutes, and the last verified copies are used during a network outage while inside the
offline grace. A broken child is reported and skipped without taking the whole catalog down.

Optional modules are never selected implicitly. A user who only needs one game installs only that
game; a licensed user can skip provider modules they do not use. Bundled modules are skipped, not
replaced. The package archive digest covers private game libraries as well as the manifest, and the
manifest is still checked by the normal loader and trust policy. A third-party module can bypass
discovery entirely with `rl module install <directory|archive>`.

### Signing a package

Publisher-side key generation and signing (the private key stays outside the launcher):

```bash
openssl ecparam -name prime256v1 -genkey -noout -out publisher-private.pem
openssl ec -in publisher-private.pem -pubout -out publisher-public.pem
scripts/sign-module.sh ./Re.Acme.Game publisher-private.pem
RL_MODULE_TRUST_MODE=pinned RL_MODULE_TRUST_KEY=$PWD/publisher-public.pem \
  rl module verify ./Re.Acme.Game
```

The script lists every regular file below the package directory except `module.json` itself (all
DLLs, the entry assembly, PDBs and data files; the strict list, not only `*.dll`), sorts them by
ordinal path, computes each size and SHA-256, and invokes `Re.ContractGen signing-payload` to emit
the v6 canonical JSON payload. `--v6` is the only accepted selector; `--v1` through `--v5` are
refused. The manifest is written with `signatureVersion: 6`, `packageFormat: 2` and the complete
`files` list. Re-sign after changing any identity field, any listed file, the permissions, a
declaration or a dependency range. A checked-in private key is never acceptable; the trust history
records signer fingerprints so a key change is visible.
