# Known gaps

Status: current · Owner: rook · Read next: [../STATUS.md](../STATUS.md)

This is the current, deliberately bounded behavior. A declaration is not a shipping feature until
production composition registers a backed operation and a test exercises it.

This page is a gap register, not a product-maturity claim. Read
[`../STATUS.md`](../STATUS.md) for the project stage and [`support-matrix.md`](support-matrix.md)
for integration and verification levels. A green gate does not make an unverified live path
supported.

## Distribution

- `Re.Module.Contracts`, `Re.Module.Sdk`, `Re.Module.Testing` and `Re.Module.Analyzers`
  `0.1.0-pre` are published on nuget.org. A source CLI detects its checkout and uses local project
  references; an installed release carries `sdk-feed/` beside `rl` and writes a generated
  `nuget.config`, so a module author can scaffold and restore without a source checkout. Normal
  package-tooling setups can restore the published prerelease directly.
- The registry release workflow validates a tag with the current protected `rook`/`rook-core`
  `main` checkouts because managed siblings are not pinned by commit in workflows. A tag is not
  validated against its own historical launcher source; the protected `production` environment and
  the release harness are the control for that substitution.
- Launcher publication is tag-triggered through `.github/workflows/release.yml`, and SDK publication
  through `.github/workflows/sdk-release.yml`. Launcher releases need `UPDATE_SIGNING_KEY` and
  `MODULE_SIGNING_KEY`; the SDK uses NuGet Trusted Publishing with the `NUGET_USER` profile-name
  secret and a nuget.org
  policy. A machine without these can run the gate and build artifacts but cannot publish. Registry
  packages and `relays.json` can be published by the `registry-v*` tag workflow, which runs
  `rook-registry/scripts/release-registry.sh`; the tagged tree must contain the staged archives, and
  the manual script remains the fallback. The current published releases were produced with the
  manual script and the `registry-YYYY-MM-DD.N` tag convention; the automated `registry-v*` path has
  also published a registry end to end. An expired or withdrawn registry release is handled by
  republishing the generated branch, not by deleting immutable release assets.
- Four distinct official ECDSA P-256 keys now sign updates/checksums, registry documents, module
  manifests and revocations. The launcher and installers embed only public halves. Rotation is a
  trusted launcher/installer change plus re-signing each artifact role; module/registry consumers
  must be re-signed or reinstalled after an anchor change. The launcher update anchor and the
  revocation anchor each support a rotation window: `RL_UPDATE_TRUST_KEY`/`RL_REVOCATION_TRUST_KEY`
  are the current anchors and `RL_UPDATE_PREVIOUS_TRUST_KEY`/`RL_REVOCATION_PREVIOUS_TRUST_KEY`
  optionally keep one previous anchor accepted, for the manifest and `SHA256SUMS` signatures and for
  `revocations.json` respectively. Both are deployment configuration; no previous key is shipped by
  default, and removing the previous variable ends the window. Module manifests already verify
  against an ordered key set, and the registry uses its configured key set, so those roles rotate by
  adding the new key alongside the old one. `rl trust rotate` stages the update/revocation window
  bundle. The launcher release workflow now supports a transition release: setting
  `UPDATE_PREVIOUS_SIGNING_KEY` and the repository variable `UPDATE_PREVIOUS_ANCHOR_SHA256` makes it
  publish an old-signed `.sig` plus a new-signed `.sig.next`, which old and new clients respectively
  verify. Committing the new embedded anchor, setting those release credentials, and removing them
  after the rollout remain operator steps; the registry anchor is still release-only. The transition
  path is covered by unit and hermetic signing/installer checks, not by a live GitHub release
  rotation. Production signing status, key custody and the remaining effectful-pack release gates
  are tracked in
  [`rook-modules/docs/production-roadmap.md`](https://github.com/rookstudio/rook-modules/blob/main/docs/production-roadmap.md).
- Revocations are a signed `revocations.json` on the registry branch, read with a jsDelivr mirror, a
  15-minute cache and offline grace. A strict JSON watermark beside `revocations.json` records the
  newest accepted domain `sequence`, canonical unsigned digest and `issuedAt`; a corrupt watermark
  fails closed, an older sequence or earlier same-sequence replay is refused, and a different
  signed document at the recorded sequence is a conflict, so replaying an older still-unexpired
  document cannot roll revocation back. Withdrawing a
  version is a deliberate generator edit, re-signing and a registry release; the feed never changes
  as a side effect of publishing packages. A key compromise still needs a new launcher anchor,
  because the feed embeds its own revocation key.
- Launcher, SDK and module versions are owned by their manifests and `Directory.Build.props`; do
  not repeat the numbers here. `scripts/release.sh check` is the one release-identity check and
  runs in the launcher gate. `ModuleContract.Version` is `5`: declarative command roots, multi-material launch projection,
  provider-derived account session material, typed account challenges, optional ordering, content
  query/apply and typed selected identity extend the contribution model, so a module built against
  an older contract is refused before load and must be rebuilt. Kernel-contract additions remain
  additive and are covered by the approval lock.
- The gate writes `SHA256SUMS` and signs it only when `RL_UPDATE_SIGNING_KEY` is set. The release
  workflow requires that key; a local gate run without it is checksum-only. A signature proves the
  sums came from the release key, not that the `install.sh` that checked them is authentic. Obtain
  the sums through the release channel.

## Modules and trust

- The unified `library` core does not dispatch another module's command in-process. For a game
  entry, `rl library play <game>` returns the game's typed `next` command (for example
  `rl minecraft play ...`); a GUI must follow that command so accounts, instances and content stay
  with the game. Only a local recipe is launched directly by the core through `LaunchWorkflow`.
- A detached local launch is recorded in the platform play-time ledger, but its terminal state is
  finalized by the daemon reconciler. Without a running daemon, `rl library running` can show the
  last known `running` row until a later reconcile; the core deliberately does not write from a
  read-only command.
- The library providers are separate modules: `proton` ships bundled with the base launcher on
  Linux and owns managed Wine/Proton runners, DXVK/VKD3D components and prefix tools;
  `library.import` owns read-only launcher scanners; `library.install` owns typed installer recipes;
  `library.metadata` owns artwork caching and online metadata. The last three are optional registry
  modules. All declare `after: ["library.local"]` and write
  recipes only through `ILibraryRecipeAuthority`, which `library.local` owns and implements over
  its internal `LibraryRecipeStore`. That keeps profile validation, duplicate handling and the
  manual-metadata precedence in one module; the raw store is not a cross-module contract.
  `proton` contributes the narrow `ICompatibilityRuntime` to `library/compatibility@1`, owned by
  `library.local`; absence falls back to system Wine/Proton. `library.import` and
  `library.metadata` own ordered provider points whose built-in scanners/providers are ordinary
  contributions, so a package can join the same chain. Store kinds are unchanged,
  but in the pre-split line the stored CLR type names moved (`Re.Module.Library.LocalGame` to
  `Re.Product.LocalGame`, the overlay entry to
  `Re.Module.Library.Runtime.LibraryOverlayEntry`, and the runner/component/install records into
  their new modules). There is deliberately no migration shim in this pre-release line; a
  pre-split development store is not upgraded, so re-add those recipes or start from a clean
  product store. Runtime helpers shared by these modules live in the non-module assembly
  `Re.Module.Library.Runtime` (`runner`, text/YAML parsing, status views, verified archives, the
  overlay repository and its merge policy); `Re.Product` keeps only the models, the authority
  contract and the compatibility seam, so the runtime never loads or mutates through a Product
  type.
- An overlay entry and its cross-process generation are two store writes. The entry is the durable
  fact; the generation is cache hygiene and is advanced best-effort after a successful write. A
  crash or unavailable state write between them can serve stale overlay data only until the
  catalog's one-second TTL, not permanently. A store with multi-entity transactions would remove
  that window, but the current `IStoreAtomic` contract is single-entity. Overlay `--clear` removes
  the user opinion and reveals the contribution/recipe fallback; it is not a hard delete.
- The local library importers are read-only snapshots of another launcher's files. They do not run
  the source client, do not keep watching it, and do not overwrite an existing Rook id. Steam
  shortcuts and installed Steam apps are deliberately separate sources (`steam` and
  `steam-apps`); the Steam module remains the canonical `steam:<id>` surface.
- Online library metadata is opt-in and provider-ordered: `rl library metadata fetch --provider
  auto|steam|igdb|steamgriddb` fills each empty field from the first provider that supplies it, and
  manual `rl library set` values always win. IGDB needs `RL_IGDB_CLIENT_ID`/`RL_IGDB_CLIENT_SECRET`;
  SteamGridDB needs `RL_STEAMGRIDDB_API_KEY`. Heroic, GOG, Bottles and RetroArch scans still use
  local files only; their importer does not fetch remote artwork URLs by itself.
- Modules are admitted by signature/digest and placed by host policy. Every game module —
  official and third-party — uses one authoring and integration model (declarative
  commands/descriptors and typed host-owned capabilities/operations). Official status changes
  admission, trust and placement only, never the module API surface. Third-party modules without
  `sandbox.grants.json` run in-process with the full `IModuleConfiguration` API by default; signed
  grants opt them into guest placement and acceptance. `modules.placement` (`RL_MODULE_PLACEMENT`)
  selects `official-guest` (default: granted modules -> guest when available; ungranted modules and
  granted modules without a guest runtime -> in-process), `official-in-process` (official add-ons
  -> trusted in-process even with grants; third-party modules keep the grant/no-grant ladder),
  `in-process` (compatibility escape hatch: the guest sandbox is disabled for every admitted
  module) or `force-guest` (all official and third-party modules must carry signed grants and run
  guest; missing grants, missing guest runtime and unsandboxed grants are refused with no
  in-process fallback). The explicit per-module unsandboxed grant overrides guest placement for a
  granted package outside `in-process`/`force-guest`; protected release members stay in-process and
  are not grant-eligible; guest placement is qualified on Linux x86-64 only. Policy is host-owned,
  there is no module or guest toggle, and changes apply on startup or the next generation, never
  per invocation. `sandbox.grants.json` is a signed capability declaration for guest execution,
  not a module-selected mode and not an authority grant; official and third-party packages are
  accepted with or without it. `usage: http` credentials are host-resolved header bindings;
  `usage: launch` and `usage: tool` credentials are host-resolved secret-looking settings with
  distinct bounded placeholders: `launch` injects `LaunchSecretMaterial` into approved launch
  workflows (merged with account material), `tool` substitutes placeholders in
  `process-session.start` arguments/environment with censoring and post-substitution validation;
  values never enter guest configuration/bootstrap or replies, and `launchable.process-start`
  does not inject credentials. A grants-bearing module runs in the guest only when placement policy
  selects the guest and its fingerprint is approved; missing Linux controls fail closed with
  `sandbox.unavailable` and never fall back in-process.
  Official packages without grants are accepted in transition in-process only (not force-guest
  eligible), and in-process official code remains trusted and can technically bypass API
  conventions; the guest placement is the enforced boundary. Signatures are admission control, not
  a sandbox.
- Per-module unsandboxed grants are implemented in the backend, CLI, typed API and desktop UI.
  A grant binds exact module id/version/canonical descriptor digest/
  tree/package digest/verifier/signer/platform/profile, requires reviewed plan hash + explicit
  confirmation (CLI `--plan-hash` + `--yes`; API `ConsentGrant` with `Write` + `Execute`), is
  profile-scoped and durable in the product store, becomes an audited tombstone on revocation, and
  is invalidated by any update/identity change. `force-guest` ignores all grants and fails closed;
  malformed store rows fail closed and refuse overwrite; there is no automatic fallback on guest
  failure. An unsandboxed in-process module has full launcher-user rights; a signature is
  admission control, not a sandbox.
- A malformed command declaration is a registration diagnostic naming the plugin; that declaration
  loses its handler and the rest of the surface stays live. A module whose `Configure` throws is not
  loaded, and the base CLI still runs. This is degradation, not isolation: in-process admitted code
  remains trusted code, and guest registration failures refuse that guest module.
- The account contract now carries typed challenges (`DeviceCode`, `BrowserUri`, `Credentials`,
  `ApiKey`, `None`) and provider-derived named session material. First-party providers use the typed
  path; the legacy three-string constructor remains source-compatible for a caller that has not
  migrated. Games still ask by capability, never by provider id. Guest modules receive account
  selection/capability queries, a host-owned session-file projection and the host-proxied
  `IAccountLaunchWorkflow` seam (which returns only explicitly non-secret visible facts and injects
  secret placeholders at the process boundary); direct broker token/material calls remain refused
  and raw tokens stay host-side. The guest account-launch seam requires a selected/authorized
  account and a capability declared in the manifest `capabilities`.
- `Re.Module.Contracts` and the thin `Re.Module.Sdk` authoring package are compile surfaces, not
  isolation. Contracts owns the entry contract, conformance, product/account/share seams, progress
  and daemon submit contracts; `Re.Module.Sdk` adds only the manifest schema and contract facade,
  with no host/kernel/application/UI/native implementation. `Re.Module.Testing` is the separate
  deterministic test host; `.github/workflows/sdk-release.yml` publishes the SDK packages through
  NuGet Trusted Publishing using the configured policy, `NUGET_USER`, and the matching `sdk-vX.Y.Z`
  tag. Isolated execution and the self-hosted worker protocol are removed at contract 5; there is
  no manifest execution label that acts as a sandbox. Guest placement is a separate host policy
  decision based on admission role, `sandbox.grants.json` and `modules.placement`; ungranted
  modules and granted modules without a guest runtime run in-process for official and third-party
  packages alike, while `modules.placement=in-process` disables the guest sandbox for every
  admitted module.
- A module implements `ILauncherModule.Configure(IModuleConfiguration)`; commands are declared with
  `[Command]` and typed payloads. The legacy `IModuleBuilder`/`Register` names, schema 1-4
  manifests, package format other than 2 and signature versions other than 6 are refused. The
  ContractGen IR generates descriptors, handlers, clients, dispatchers, WIT/Dart bindings and a
  deterministic test broker from one closed schema; typed payloads travel through the command
  catalog and typed daemon contract, and a third-party module payload stays a raw map for its own
  adapter.
- A command's `Requires` metadata is enforced centrally: the adapter maps it to a Respect
  dependency, so a supplied option whose required consent/sibling flag is absent is refused before
  the handler runs. `ParamEffect`, `preflight`, `execution` and the generated form's authorization
  switch remain catalog/presentation metadata; a separate effect flag such as `--allow-write` still
  has to be checked by the handler. A third-party command that ignores its own effect flag is a
  module bug, not a platform rejection.
- Third-party import and metadata providers use `ILibraryImportSource` and
  `ILibraryMetadataProvider` on `library/import@1` and `library/metadata@1`; the owner resolves
  them from the broker. The installer engine has no provider point: its typed recipe steps are a
  closed data/effect vocabulary with one engine, not a family of implementations.
- `Re.Module.Sdk` is the thin authoring facade over `Re.Module.Contracts` plus the manifest
  schema; it bundles no host, kernel, application, UI, GameKit, database or native implementation.
  `Re.Module.Testing` carries its own private host/test assemblies. The Steam toolkit lives with
  the Steam provider under `rook-modules/libs/Re.Steam` and modules reference it through
  `$(ModulesRoot)`; the loader treats provider libraries as module-owned, so each package carries
  the copy it was built against. Progress rendering lives in `Re.Cli`; `Re.Product` carries only
  the progress contract and an injected `IProgress` seam.
- A scaffold still gets conformance only by default; `--testing-version` selects the packaged test
  host, while a local `--contracts-project` infers the sibling project.
- Contract 5 accepts exact manifest schema 5, package format 2 and signature version 6 only.
  Signature version 6 is the domain-separated canonical descriptor signed with
  `rook.module.descriptor.v6`; it binds publisher, identity, entry digest, minimum host API,
  package format 2, static declarations (kind, distribution, execution, contract version,
  dependencies, settings, capabilities, platforms, games and command roots), targets, schemas,
  routes, exports/imports, limits and every regular file path, byte size and SHA-256 in the module
  directory, and the loader refuses any unlisted regular file. Versions 1 through 5 (including the
  old signed-entry-only and file-only forms) and schema 1-4 manifests are refused; there is no
  permissive fallback. Registry installs also verify a whole-archive SHA-256 before extraction; a
  local directory install relies on the v6 descriptor tree binding instead of an archive digest.
- `rl module verify` checks manifest, compatibility, digest, signature, revocation, assembly ABI,
  entry metadata, declared dependencies and the file-tree digest without loading the assembly.
  `--load` requests the same structural entry metadata check and never executes module code.
  `install`, `update`, `rollback`, `registry install` and `registry update` stage packages through
  the same data-only inspection; no package code executes during a package mutation. The next
  launcher startup places an admitted module according to host placement policy; a
  package that is later refused by placement or deployment policy is not executed.
  Every mutating path resolves the signed revocation feed first; a revoked version is refused before
  any installed directory moves. A module root lock and a journal make installs, updates, rollbacks
  and index installs recoverable after a crash; the next module operation or launcher/daemon
  startup rolls an interrupted set back before modules are scanned. Receipts below `.receipts/` record resolved dependency edges and feed
  `module audit` and `remove`. Every successful mutation also rewrites `modules.lock.json` from the
  receipts; `rl module restore` reinstalls the exact archive URLs/digests in one transaction. The
  lock is unsigned and does not pin future resolution; local directory installs are recorded but
  restore refuses them; a local archive keeps its path/digest and is restorable while present.
- `rl module registry update ID` and `rl module registry update --all` resolve the newest signed
  offer for modules whose manifest declares `distribution: registry` and use the same download,
  staging, trust and rollback path as `registry install`. A module installed from a local directory
  is skipped; a bundled module is never replaced. One resolved request (the root and every selected
  dependency) is staged, validated and committed as one transaction: a download, validation or
  mid-commit failure restores every moved package. `--all` resolves every installed registry root
  against one shared selection and commits the whole plan as one transaction; a cross-root conflict
  or any failed package leaves the profile untouched. The lock records the committed set; it is not
  consulted as a version preference by update.
- `IStore` remains the upsert/read/delete/query surface. `IStoreAtomic` is the optional
  cross-process insert-if-absent and read-modify-write capability; the SQLite and in-memory stores
  implement it, and `ComponentStore` forwards plain entities while refusing component kinds on the
  atomic path so their stored version is never bypassed. The local-library repository uses it, so
  two CLI processes cannot both create the same id or lose a launch-count update. A store that does
  not expose `IStoreAtomic` still falls back to the repository's process-local gate.
- Guest placement is the supported isolation path on Linux x86-64. A module with signed
  `sandbox.grants.json` is placed in the guest runtime when host placement policy selects the
  guest and the helper/profile controls and per-profile grant approval are present; on Linux,
  missing controls or approval fail closed (`sandbox.unavailable` or
  `sandbox.grant-consent-required`) and the module is refused, never loaded in-process. On
  platforms without a guest runtime, granted and ungranted modules resolve in-process under the
  non-strict policies, while `force-guest` refuses grants-bearing modules with no in-process
  fallback. Third-party registry modules are not guest-only by default: ungranted packages run
  in-process with the full API, and signed grants opt them into guest placement and acceptance.
  An explicit per-module unsandboxed grant overrides guest placement for a granted package outside
  `force-guest` (backend/CLI/API/desktop UI), while `in-process` disables the guest sandbox for
  every admitted module. Protected release members stay in-process as trusted code and are not
  grant-eligible.
  Official modules are admitted through the signed
  official-addon inventory/snapshot and then placed by `modules.placement`: a signed official
  package carrying grants can run in-process under `in-process`/`official-in-process` or in the
  guest under policy/emergency (`official-guest` with grants or `force-guest`) without a
  different codebase. Official packages without grants are accepted in transition in-process only
  and are not force-guest eligible; all new or migrated official games must ship signed grants and
  pass guest acceptance, and CI exercises both placements for grants-bearing official games.
  Official first-party add-ons are admitted only from the host-owned content-addressed store under
  `<user-modules>/.official/store/` when an exact entry in the update-key-signed `official-addons`
  snapshot approves the bytes, role, RID, contract/API, descriptor, file tree and dependency
  closure. The verified cache/watermark lives under `trust/official-addons/<channel>/`; missing,
  corrupt or expired evidence disables only the add-on branch while bundled modules continue. The
  daemon scheduler optionally refreshes the official add-on inventory periodically (default every
  6 h; first pass waits the larger of the scheduler initial delay and interval; disabled when the
  interval is non-positive or the generation provides no refresh service; failures are logged and
  do not disrupt content-update scheduling). The explicit foreground `rl module official refresh`
  command and signed-registry install/update/rollback store path remain; withdrawal still takes
  effect on the next generation/startup, not in already-executed code. Guest placement also has
  these current limits: no OS filesystem or cgroup quota — state/cache byte budgets are accounting
  checks before dispatch, periodically during dispatch (30 s default, injectable), at host-call
  boundaries including `process-session.wait`, and after dispatch/failure; an overrun cancels the
  in-flight dispatch with `sandbox.storage-limit`, but concurrent writes between checks can still
  overrun the declared limit; the native helper command mode used for guest
  process sessions has a restricted syscall allowlist with no network sockets and no `kill(2)`, so some JVM
  or tool features may fail, and its qualification smoke needs a delegated cgroup service; guest
  HTTP streaming has a 2 GiB cumulative response cap and a per-chunk idle timeout; HTTP credential
  grants (`usage: http`) require a declared secret-looking host setting and header binding with an
  optional prefix (missing required, invalid, unknown-origin or overlapping same-header bindings
  fail closed; `optional: true` skips missing), inject only for matching granted origins per
  request/redirect hop and never expose the value to the guest; `usage: launch` and `usage: tool`
  grants require a declared secret-looking host setting, distinct bounded placeholder and known
  origin (missing required/invalid/undeclared/duplicate fail closed; `optional: true` skips
  missing); launch grants inject placeholders through `LaunchSecretMaterial` into approved launch
  workflows (merged with account launch material) and tool grants substitute placeholders in
  `process-session.start` arguments/environment, censor the resolved values and validate
  post-substitution bounds; values never enter guest configuration/bootstrap or replies, and
  `launchable.process-start` does not inject credentials; account launch material requires a selected/authorized account and manifest-declared
  capability and returns only explicitly non-secret visible facts; large share payloads and
  documents use host-owned chunked blob staging under the unchanged 48 KiB inner request and 64 KiB
  host-call envelopes, and guest share apply receives host-derived one-shot dispatch consent only
  for declared source prefixes and launchables needed by the approved apply; unsupported guest
  contributions (`accountProvider`, `storeIntegration`, `daemonHandler`) are recorded and
  unavailable, while launch extensions, share, server-browser (including join), netplay,
  attachments, vocabulary, fixed plugin exports, content-sort, doctor probes and game status are
  supported; legacy CLR generic extension points are in-process only and guest registration rejects
  them with `guest.legacy-extension-point`; ContractGen schema v2 accepts optional
  `extensionPoints` declarations and generates typed provider/client adapters with payload
  validation for their named operations, while the generic lane still carries bounded opaque strict
  JSON and `sandbox.grants.json` `exports` is not a generic contract-enforcement mechanism;
  selected-file dispatch consent uses exact normalized host paths; the CLI resolves relative
  `ParamControl.File`/`ParamControl.Directory` values to absolute paths against the host cwd
  before dispatch, while daemon-originated relative invocations still lack client-cwd consent
  and are not covered; pre-release in-process module state
  and pre-split library stores are not migrated — there are no users yet and the project starts
  clean, so old state is neither imported nor auto-upgraded; and there is no background
  grant/revocation scheduler beyond the periodic official add-on inventory refresh and explicit
  commands. Sunrise, SS14, the HoYo family (Genshin, Honkai,
  HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale and DRG carry signed grants and guest tests.
  In-process official code remains trusted and can technically bypass API conventions; the guest
  placement is the enforced boundary. Persistent guest setup roots require explicit module settings
  (RimWorld `RL_RIMWORLD_DIR`, `RL_RIMWORLD_CONFIG`; Terraria `RL_TERRARIA_DATA`; Minecraft
  `RL_PRISM_INSTANCES`; Hytale `RL_HYTALE_ROOT`, `RL_HYTALE_GAME_DIR`, `RL_HYTALE_USER_DATA`; HoYo
  family `RL_GENSHIN_DIR`, `RL_HONKAI_DIR`, `RL_HSR_DIR`, `RL_ZZZ_DIR`, `RL_HOYOPLAY_DIR`; DRG
  `RL_DRG_DIR`; Steam handoff `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`) because a guest cannot use
  ambient home paths. The official `accounts.hytale` and `accounts.ss14` account providers are
  host-trusted components inside the single `hytale` and `ss14` game packages (`components.json`);
  account providers are not a supported guest contribution and those components are
  refused/skipped under `force-guest`. DRG's required `drg-codec` pak codec is a host-trusted
  component inside the single `drg` package (`components.json`) invoked through the generic
  contract lane with `ExtensionOperationScope`; `force-guest` refuses/skips it, so DRG pak
  operations fail closed there while the main guest module still loads. `drg-mint` is an
  independent optional package contributing through `drg/integration@2` without modifying DRG
  source; it is not a component of `drg`. Minecraft guest mode reaches additional content-store
  roots configured through `KernelWorkspace.AdditionalStoreRoots` (`RL_KERNEL_STORE_ROOTS`) under
  the approved `kernel-store` grant (included in consent fingerprint and host/worker/process
  scopes) but no ambient Prism discovery outside `RL_PRISM_INSTANCES`; Hytale guest mode only
  reaches its declared fixed origins and refuses arbitrary mirror hostnames. DRG guest mode
  supports the declared public mod.io origins and explicit `RL_DRG_DIR`/Steam root settings;
  local mod files are passed explicitly with `--file` and host-staged through `ISelectedFileAccess`
  into module staging (raw local paths in `sources` are rejected when that seam is present);
  arbitrary third-party URLs fail closed, and state/cache grants are 1 GiB each. Per-module unsandboxed
  grants exist in CLI/API/backend and desktop UI. One module
  generation uses one collectible `AssemblyLoadContext`, so
  modules can share private dependencies; unloading is all-or-nothing and in-process modules in one
  generation remain able to see each other's types and services.
  A running daemon drains command and operation sessions, swaps to a fresh generation and unloads
  the old context in the same process. A one-shot CLI process exits instead. The unload is a GC
  boundary, not a guarantee that an object graph with an external root disappears; on Windows a
  DLL mapped by the old generation can still prevent an in-place update until collection completes.
  Registry resolution uses a deterministic bounded backtracking constraint solver (10,000
  candidate steps) that tracks installed/provided versions as candidates alongside signed offers
  and fails if no single version satisfies every range. Signed offers requiring a newer
  `minHostApi` stay structurally valid but are hidden per candidate with a registry warning
  instead of invalidating the whole registry; updates also enforce unchanged installed
  dependency ranges and validate reverse dependents before staging. The lockfile is an explicit
  restore snapshot, not a general-purpose package manager.
- The account provider modules declare game-session capabilities; Microsoft advertises the Minecraft
  Java session flavor. A different game needs its own capability/provider contract.
- Recipes is provider-driven for loader families and package sources; its pack contract is public,
  the shared loader engine has no implicit BepInEx defaults, and module loading rejects an owner
  plugin from a different module. A loader provider now supplies compiled install rules, headless
  choices, mod types and activation/order files; profile schema 2 records the rule, type, answers,
  plan hash and explicit load order. FOMOD and manual mapping are compiled provider helpers over
  the neutral `Re.GameKit` planner, so a provider adds either without a Recipes change. The
  published registry set is signed and a fresh-root install resolves `loaders 0.6.1-pre` +
  `thunderstore 0.2.0-pre` + `recipes 0.9.0-pre` with no dependency error. Classic MelonLoader,
  UnityModManager, Northstar, GDWeave and Shimloader now have first-party descriptors and install
  rules, and curated packs cover Backpack Hero (classic MelonLoader), A Dance of Fire and Ice
  (UMM), Palworld and twelve more Shimloader games, WEBFISHING (GDWeave) and Titanfall 2
  (Northstar). Northstar uses
  merged profile deployment so its package's built-in mods survive activation. The generic
  deployment engine has an opt-in per-file winner policy; Recipes
  package bytes are shadowed per owner, not overwritten. Provider
  withdrawal and restoration in a live Recipes host are covered; the provider modules have no
  plugin of their own, and `module list --health` stays base-only by design. Continuation criteria
  are in [`../workspace/provider-roadmap.md`](../workspace/provider-roadmap.md).

## Product behavior

- Shared profiles move by code, file or feed. There is no hosted discovery directory or account
  backend; a follower needs the owner to publish a new revision. The daemon checks tracked feeds
  unattended but applies only profiles with per-profile auto-apply on; a one-shot CLI process
  schedules nothing. Rollback restores a stored generation on this machine and needs no feed.
- Shared attachments are capped at 24 MiB total; worlds and large asset packs remain outside the
  feature.
- Plan-time metadata reads happen before a reconciliation capability exists and are outside the
  effect journal. The cache is rebuildable; the read is not a kernel effect.
- An interrupted operation is recovered and surfaced, not resumed from its middle: recovery
  reconciles effects, it does not replay the remaining plan. Content downloads are the exception:
  `ContentFetcher` keeps a verified `<file>.part` with metadata beside the destination and resumes
  it with a ranged request, re-hashing the bytes already present before appending. Transient
  network/IO failures and 408/429/5xx responses are retried up to four attempts with a short
  backoff and `Retry-After`; the `.part` survives retries and a final failure.
- Writing reconciliation copies when the store and world sit on different volumes. The install
  succeeds but loses the clone/link saving, so it costs the space of a second full tree; doctor
  reports `storage-capacity-cross-volume` as a warning and points at relocating the store as an
  optimization, not a requirement. An operator can instead configure more than one store root with
  `RL_KERNEL_STORE_ROOTS` (an OS path list): lookup and materialization use the first root that
  holds a blob, and admission prefers a root below its target when `RL_KERNEL_STORE_CAPACITY`
  names soft byte targets (`ROOT=SIZE` entries on the same path list). With no target, or once
  every target is full, admission chooses the root with the most free space (primary on a tie).
  A target is not a write quota.
  `rl storage usage|verify` audits all roots, counts a duplicated blob once in the aggregate and
  reports each root's addressed bytes. `rl storage relocate <target> [--from <root>] --yes` drains
  one configured root into another after re-hashing, copies to a pending file, verifies, renames
  and only then removes the source; it is resumable and leaves a corrupt source in place.
  `rl storage rebalance [--yes]` derives a plan from those targets and moves overflow out of every
  over-target root into roots with room, using the same verified copy; roots without a target are
  never drained. It is an explicit operator command, not a background daemon, and it fails with
  `storage.balance.incomplete` when the excess cannot fit anywhere. `rl doctor` reports
  `storage-target-exceeded` with the root, bytes and target and points at the rebalance command.
  Environment lists are read at process start.
- The content store can be audited without mutation. `rl storage usage` reads the on-disk layout
  and reports blob count, total bytes and the per-algorithm split; an absent store reads as zero
  and is not created. `rl storage verify [--strays]` re-hashes every blob against the digest that
  names it and reports corruption with the expected and found digests, plus, on request, files that
  do not spell a valid `<algorithm>/<2-hex>/<hex>` blob. Verification is read-only: it deletes,
  moves and repairs nothing, so a corrupt blob is recovered by reinstalling the affected content
  and a stray is left for the operator. Corruption makes `verify` a failed result; strays do not.
- `IProcessSessions` and the kernel's `IManagedProcessHost` persist one JSON record per detached
  process under the runtime `processes` directory, so another process or a restarted daemon lists,
  reads and stops the session by id. A supervised launch still waits for the game and is cancelled
  with its command; only a detached launch (the daemon default, or `--detach`) is durable and
  independent of the command that started it. An explicit `--detach` is refused when the ecosystem
  declares post-exit hooks (`launch.detach-hooks`), because hooks must run after the game exits;
  the daemon's default detach silently keeps such a launch supervised instead.
- Live command children do not survive a core-daemon restart, and the child itself is not resumed.
  Kernel work stays in the durable journal, and the daemon records hosted operations so a restarted
  daemon reports interrupted work as recovery-required instead of pretending it finished. A
  detached game session is not a command child: it has its own durable record, stays running across
  the restart, and is closed by pid reconciliation or `rl session stop`.
- One operation ledger: the typed daemon (`rl daemon run`) owns command execution, sequence-numbered
  event history and the merged operation list. `rl ops list` and clients see the same operations
  over the private per-user endpoint.

- Game-neutral content is read/plan/install plus optional file deployment
  (`rl content list|search|plan|install` and `status|conflicts|diff|deploy|verify|ingest|purge`).
  `content ingest` adopts modified or untracked bytes as external records: it writes the ownership
  record only, and the engine preserves those records when a later desired set does not name them.
  A game's own desired entry at the same path still replaces the external file through a backup.
- Content-update checks are cached per game/instance for five minutes in the durable update settings;
  `rl content update list --refresh` bypasses the cache and a successful apply invalidates it. The
  cache stores the adapter's answer, not a deployment hash, so it shortens repeated policy/launch
  checks but does not make a first check incremental. A shallow deployment inspection reuses the
  ownership record's digest when a target's size and mtime still match, so repeated status does not
  re-hash every byte; `content verify` and a deep inspection deliberately re-hash and expose a
  same-size, same-timestamp edit. The metadata shortcut is a fast path, not byte proof.
- The durable download queue (`rl content download ...`) is single-writer per state directory. It
  deduplicates destination+digest, keeps alternate URLs as aliases, and reuses the fetcher's
  verified `.part`; a process cannot preempt another process's socket, so pause/cancel become final
  when the active transfer ends and resume starts from the part. The queue is explicit, not a
  daemon scheduler.
- The mapped archive installer (`rl content archive plan|apply`) is neutral and mapping-driven: a
  caller supplies the root, archive-prefix mappings and headless choices. It extracts zip/tar/7z
  under the normal archive limits and hands the selected files to the deployment engine; RAR is
  refused at the container header (7z is read through SharpCompress under the same limits).
  `rl content archive fomod` parses `fomod/ModuleConfig.xml` with explicit headless group choices
  and evaluates flag and game-version dependencies. `fomod-apply` verifies the plan hash and
  writes the selected sources through the deployment engine. Archive/FOMOD planning accepts an
  optional read-only `IInstalledFileInventory`; a file dependency resolves only from explicit
  Missing/Inactive/Active/Unknown observations, and an absent inventory or Unknown observation
  warns and stays unresolved rather than guessing (a condition needing it is not applied).
  Recipes supplies an inventory from the current profile plus the observed game tree.
- Install is a
  delegated `IContentApply`: the game owns the closure and package mutation, and a game without the
  capability returns `content.no-apply`. A game that also exposes `IContentDeployment` gets the
  platform's neutral ownership/plan/journal/backup engine; games without it are unchanged. Search
  accepts a source token, a one-based page and the instance's game version; a game that publishes no
  digest uses the observed-integrity cache and records the observed SHA-256, which is corruption
  evidence, not provider verification. Minecraft, RimWorld, Terraria, Hytale and DRG implement apply; SS14 and
  Sunrise expose no user-content mutation path because their content is server/runtime state, not
  a user-owned mod profile. DRG manages the active profile, the content-addressed library and a plain
  `mods_P.pak` build. The independent optional `drg-mint` package supplies cooked-asset patches and
  the runtime file through `drg/integration@2`; it is not shipped in the `drg` package and DRG does
  not depend on it. Terraria verifies a pinned `ContentSelection.Version` against the current
  Workshop catalog and refuses a mismatch instead of silently installing the current item.
- P2 content planning is additive and read-only: schema-3 collections expose ordered phases,
  optional choices, dependencies/conflicts and patch targets through
  `rl content collection plan`; `ContentSortPlanner` is a deterministic tier-aware topological
  order for an `IContentSortProvider`, including forced edges, incompatibilities and explicit
  conflict kinds; modules register neutral providers through
  `IModuleConfiguration.AddContentSortProvider`, and `ContentKnownFileIndex` stores SHA-256 plus provider
  MD5/xxHash3 identities. `content collection apply` resolves and writes each phase through
  the game's own `IContentApply` with cumulative selections; collection patches are still plan
  evidence only. There is no shipped Bethesda provider and no provider-known-file feed yet: those
  need a game-specific provider and a signed source.
- 7z is read through SharpCompress under the same entry/total/link limits as zip/tar; RAR remains
  refused at the container header. The package and MIT notice are recorded in
  [`THIRD-PARTY.md`](../THIRD-PARTY.md).
- Save snapshots are local manifests only (`rl saves`), for a game that implements `ISaveGame`
  (Minecraft and RimWorld today); no hosted or cross-device save sync is implemented. Their blobs
  are exposed through `IContentReferences`, and a game collector unions that set with its own
  instance reachability, so a snapshot's bytes are not reclaimed while its manifest exists.
- `rl diagnose` is local and read-only. It reports only the causes a game adapter encodes; it does
  not upload logs or infer a rule from a file name.
- `RLSHARE1` schema 2 carries an optional content manifest and per-file review. Minecraft, Hytale,
  RimWorld, Terraria and Recipes emit one; SS14 shares server state and intentionally has no
  manifest, so it cannot be filtered with `--only`/`--skip`. The platform does not parse a game's
  archive.
- Netplay game adapters exist for Minecraft, Terraria and SS14 with hermetic launch tests; no live
  game-client join is verified. Valheim has no netplay adapter: its recipes pack exposes no join
  address and the Steam-backend `+connect` path is unproven. RimWorld and Hytale dedicated remain
  manual-UI joins.
- Discord join publishes an `RLPARTY1` secret only after `rl discord join --enable`; a delivered
  invite is stored until `rl discord join --yes`. There is no Discord OAuth, friend graph or
  automatic join.

## Desktop and platforms

- An Avalonia desktop client lives in `apps/desktop/` (`Rook.Desktop.Core` + thin
  `Rook.Desktop.App` with headless and real-daemon integration tests) over the typed daemon API,
  but it is not yet packaged or distributed. The old generated desktop shell, its payload codegen
  and its platform packaging jobs have been removed. The CLI remains the primary and supported
  surface. The local-library command still materializes the full filtered list in memory.
- The CLI and `Re.Daemon.Client` use the per-user endpoint layout (`daemon.sock` plus
  `daemon.token` on Unix, `daemon.endpoint` on Windows) and report `daemon.unavailable` when the
  endpoint is absent. The desktop client uses the same typed daemon client.
- Windows has a loopback daemon endpoint with a per-run token, a native `rl daemon start` path, a
  full native test suite and a per-user CLI package. `scripts/package-windows.ps1` assembles `rl`
  and base modules; `installer/rook.iss` installs the CLI under `%LOCALAPPDATA%\Programs\Rook`.
  Product state lives under `%LOCALAPPDATA%\rook`, and only small configuration roams. A module
  whose files a running process still holds is renamed out of discovery on removal and deleted by
  the next process, instead of failing the remove. The package is unsigned until the release
  environment supplies an Authenticode certificate; there is no Windows update manifest,
  DPAPI/Credential Manager vault or full live game journey yet. macOS CLI/daemon sockets have a
  native CI build and detached-daemon smoke; macOS signing/notarization, credential storage,
  packaging and native Steam/game client checks remain unverified.
- The signed update source is
  `https://github.com/rookstudio/rook/releases/latest/download/update.json`; the release workflow
  publishes `update.json` and `.sig` beside the signed checksums. The manifest names the archive
  SHA-256 and an optional desktop archive/digest. `rl update apply` verifies the CLI archive, runs
  the staged `rl --version`, swaps the CLI tree and retains the replaced tree for `rl update
  rollback`. `rl update desktop check|apply|rollback` targets the separate `rook/app` root for a
  future desktop bundle and stages `app.pending`; the desktop app is not yet packaged or
  distributed in this tree. A running typed daemon is drained and restarted only when it is idle: no operation is active, no
  game session is running, it is not already draining and its handshake is compatible; otherwise
  the result reports a deferred restart or restart required and `rl daemon status` prints a `Skew`
  field when the daemon's launcher version, wire protocol, API or module contract differs from the
  CLI, and the typed handshake refuses an incompatible daemon.
- Tray integration, single-instance focus handoff, background updates and localization remain
  unimplemented in the Avalonia desktop client.
- Linux Secret Service is required for online credentials; there is no plaintext fallback.

## Games

- Minecraft, Sunrise, Terraria, RimWorld, SS14, DRG and Hytale are compiled modules in
  `rook-games`. Valheim and R.E.P.O. are curated data packs in `rook-modules`' `recipes` runtime,
  not separate compiled modules. Their hermetic journeys are in the owning repository gates; live
  JVM/Steam/client checks remain opt-in and are documented in each game's README and in
  [`support-matrix.md`](support-matrix.md).
- The `recipes` family has deliberate limits. Each card maps every named profile as a content
  instance (`<pack>/<profile>`, with `install` as the active-profile alias and a truthful `IsActive`)
  onto `IContentGame`, `IContentEdit`, `IContentApply` and `IContentUpdate`, so `rl content ...`
  and `rl updates ...` reach a pack through the same resolver and profile writer as `recipe mods`.
  Enabled state is always editable. A provider family may declare `SupportsLoadOrder`; recipes then
  stores schema-2 `loadOrder`, exposes `recipe mods order` and the platform `ReorderAsync`/`SortAsync`
  edits, and lets the family render its own order file during activation. A family without that
  capability refuses order edits. Each package also records its install rule, mod type, headless
  `group=value` choices and plan hash. Providers get a compiled FOMOD/manual helper over the
  neutral planner (FOMOD file dependencies use the optional inventory) rather than rebuilding
  those parsers. `IBackupGame` covers the local launcher layout and `ICaptureSource`
  covers Steam's screenshot folder; there is still no verified game save root or netplay endpoint,
  so `ISaveGame`/`INetplayGame` are not claimed. Classic MelonLoader, UnityModManager, Northstar,
  GDWeave and Shimloader descriptors and rules ship; curated packs cover Backpack Hero, A Dance
  of Fire and Ice, Palworld and twelve more Shimloader games, WEBFISHING and Northstar.
  Compiled deployment callers can opt into the engine's per-file winner policy, and Recipes
  materializes the profile winner and shadows the losers. A separately
  shipped signed feed lives in one immutable generation store
  (`<data>/recipe-packs/generations/<index-sha256>/` selected by `feed.json`) written by both
  `rl feed install` and `rl recipe packs check/update/rollback`; flat legacy feeds are ignored
  without migration, old generations are not pruned automatically, and activation is
  restart-scoped because cards are composed at module load. Thunderstore has no reviewed game-version compatibility source, so recipes
  truthfully reports the `latest` policy and keeps exact pins, loader requirements and file
  verification as its safety net (`FR-0119`).
- Steam and Library home cards are dynamic: each module registers an `IGameStatusProvider` on the
  shared `IGameStatusRegistry`, and every `rl status`/`rl overview` read re-queries it. Steam
  re-discovers the local library on a 5-second TTL (local file I/O, no network); `library.local`
  calls `repository.ListAsync` on every read, and the `library` core reads the registry plus its
  `library.overlay` store. An app installed or a recipe imported or removed while the daemon runs
  appears or disappears on the next read without a module reload. The desktop client reloads
  through explicit route refresh and state events; there is still no change-push notification
  for module-owned game card content over the wire.
- Terraria is Steam-only: Steam owns its install, updates and process, and the launcher reports
  ownership as unknown and refuses a launch it cannot prove.
- RimWorld, Terraria, Minecraft, Hytale, the HoYo family and DRG are guest-migrated, but their
  persistent setup roots require explicit module settings rather than ambient home discovery:
  RimWorld uses `RL_RIMWORLD_DIR`, `RL_RIMWORLD_CONFIG` and `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`;
  Terraria uses `RL_TERRARIA_DATA` and `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`; Minecraft uses
  `RL_PRISM_INSTANCES` for Prism discovery and reaches additional content-store roots from
  `RL_KERNEL_STORE_ROOTS` under the approved `kernel-store` grant; Hytale uses `RL_HYTALE_ROOT`, `RL_HYTALE_GAME_DIR` and `RL_HYTALE_USER_DATA` and
  only reaches its fixed declared origins; the HoYo family uses `RL_GENSHIN_DIR`, `RL_HONKAI_DIR`,
  `RL_HSR_DIR`, `RL_ZZZ_DIR` and `RL_HOYOPLAY_DIR`; DRG uses `RL_DRG_DIR`,
  `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT` and only its declared mod.io origins. DRG's `drg-codec`
  host-trusted component loads in-process with the trusted package and is refused/skipped under
  `force-guest`; the independent `drg-mint` package follows its own identity's placement policy.
  Guest DRG stages local mod files through host `--file` (`ISelectedFileAccess`) into module
  staging; raw local paths in `sources` are rejected when that seam is present, and arbitrary
  third-party URLs fail closed. A configured path outside the granted root is refused;
  this is a guest sandbox limitation, not an overridable environment lookup.
- Sunrise's installer downloads and unpacks directly, and Steam-owned install/update/launch
  (Terraria, Valheim) is an external handoff. Those effects are not journalled, so kernel recovery
  does not reconcile or replay them; the module or Steam owns cleanup. Minecraft, Terraria's mod
  files, RimWorld and Valheim use the journaled path, including roots outside the kernel workspace.
  See the 2026-11-29 amendment in [`app-invariants.md`](app-invariants.md).
- Minecraft's plan and install path is proven against the gate's stub and an opt-in live client; a
  cold live run needs network, a display and a managed Java runtime.
- Hytale offline launch has no live evidence. Hermetic tests assert the offline invocation carries
  no token arguments or secret material, that Play renders the offline caveat, and that a fake client
  exiting for a missing offline token is reported as a failed launch rather than a success. Those
  tests do not prove the current stock client accepts the path. The module passes a local name and
  UUID to the stock client and never patches it or runs an authentication server; the current client
  is reported to require an offline token, so the path may refuse. The official downloader also needs
  account-bound device approval, and no mirror is bundled. `FR-0035` tracks the offline contract.
- ReLib's `DescribeNatives`/`ExtractNativesAsync` handle both metadata shapes: the legacy per-OS
  `natives` map and a modern standalone library whose coordinate carries `:natives-<platform>`.
  Hermetic tests cover both; a live LWJGL 2 extraction run remains manual.
- SS14's built-in in-process loader extracts native libraries from the signed engine archive at run
  time. The module does not ship a standalone `SS14.Loader` or a prebuilt native set;
  `RL_SS14_LOADER` uses one the user already installed, and a real authenticated client launch is
  opt-in only.

## Deliberate non-goals

- No game-specific compatibility layer for store DRM or anti-cheat.
- No hosted launcher account, telemetry service or profile directory.
- No claim that a signed module is sandboxed.
- No release claim for a platform that has not been built and started on that platform.
- No generic user-content apply for SS14 or Sunrise. SS14 content is server/runtime state, and
  Sunrise exposes local mod files without a catalog or enable/disable state. A synthetic content
  profile would misrepresent both; the platform returns `content.no-apply` instead.
