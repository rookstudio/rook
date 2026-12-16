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
  15-minute cache and offline grace. The cache records the newest accepted `issuedAt` in a monotonic
  watermark beside `revocations.json`; a signed list or cache older than that watermark is refused,
  so replaying an older still-unexpired document does not roll revocation back. Withdrawing a
  version is a deliberate generator edit, re-signing and a registry release; the feed never changes
  as a side effect of publishing packages. A key compromise still needs a new launcher anchor,
  because the feed embeds its own revocation key.
- Launcher, SDK and module versions are owned by their manifests and `Directory.Build.props`; do
  not repeat the numbers here. `scripts/release.sh check` is the one release-identity check and
  runs in the launcher gate. `ModuleContract.Version` is `4`: declarative command roots, multi-material launch projection,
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
- The optional library providers are separate registry modules: `proton` owns managed
  Wine/Proton runners, DXVK/VKD3D components and prefix tools; `library.import` owns read-only
  launcher scanners; `library.install` owns typed installer recipes; `library.metadata` owns
  artwork caching and online metadata. All four declare `after: ["library.local"]` and write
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
- Modules are trusted startup code in the launcher process. Signatures are admission control, not a
  sandbox: a module can read the launcher's filesystem, environment and network.
- A malformed command declaration is a registration diagnostic naming the plugin; that declaration
  loses its handler and the rest of the surface stays live. A module whose `Register` throws is not
  loaded, and the base CLI still runs. This is degradation, not isolation: admitted code remains
  trusted in-process code.
- The account contract now carries typed challenges (`DeviceCode`, `BrowserUri`, `Credentials`,
  `ApiKey`, `None`) and provider-derived named session material. First-party providers use the typed
  path; the legacy three-string constructor remains source-compatible for a caller that has not
  migrated. Games still ask by capability, never by provider id.
- `Re.Module.Contracts` and `Re.Module.Sdk` are packages, not isolation. Contracts owns the entry
  contract, conformance, product/account/share seams, progress and daemon submit contracts; Sdk is
  the full package with a compatibility shim for the old entry names. The gate packs both and
  compiles a consumer against each; `.github/workflows/sdk-release.yml` publishes the SDK packages through
  NuGet Trusted Publishing using the configured policy, `NUGET_USER`, and the matching
  `sdk-vX.Y.Z` tag.
  Isolated command execution is an execution mode in the
  host, not a second ABI; WASM or fully out-of-process registration would still be a separate module
  ABI.
- A module is one hand-written `ILauncherModule.Register`: commands are registered with
  `builder.AddCommand<TCommand, TInput, TResult>()` or
  `builder.AddCommandsFromAssembly(assembly, serviceType)` and their typed payload is declared
  with `[Payload(typeof(...))]`. The assembly helper removes the hand-maintained generic list but does
  not generate input records or payload shapes. The built-in Dart/JSON payload registry covers the
  platform payloads and every official module discovered from the sibling `rook-modules` and
  `rook-games` checkouts by `scripts/check-gui-payloads.sh`; a third-party module payload stays a
  raw map for its own adapter.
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
- `Re.Module.Sdk` bundles `Re.Cli.UiKit` and `Re.GameKit`; the Steam toolkit lives with the
  Steam provider under `rook-modules/libs/Re.Steam` and modules reference it through
  `$(ModulesRoot)`. The Minecraft module references the UI surface assembly directly. Progress
  rendering lives in `Re.Cli`; `Re.Product` carries only the progress contract and an injected
  `IProgress` seam. GameKit and Re.Steam are compile surfaces, not host-shared assemblies: the
  loader treats them as module-owned, so each package carries the copy it was built against.
- A scaffold still gets conformance only by default; `--testing-version` selects the packaged test
  host, while a local `--contracts-project` infers the sibling project.
- A `signatureVersion: 2` signature covers every regular file in the module directory except
  `module.json`, and the loader refuses any unlisted regular file. Versions 3, 4 and 5 also bind the
  manifest declarations the loader acts on (entry point, kind, distribution, execution, `after`
  ordering, settings, capabilities, games and command roots), version 4 adds the normalized
  dependency graph, and version 5 adds the declared operating-system platforms, so changing any of
  them requires re-signing. Version 1 is `signed-entry-only` and is accepted only outside pinned
  trust; permissive trust accepts version 2 as file integrity, while a pinned host requires version
  4 and refuses versions 1, 2 and 3, and requires version 5 when `platforms` is declared. Registry
  installs verify a whole-archive SHA-256 before extraction; a local directory install has no
  archive digest, so versions 2 and later bind sibling files.
- `rl module verify` checks manifest, compatibility, digest, signature, revocation, assembly ABI,
  entry metadata, declared dependencies and the file-tree digest without loading the assembly.
  `--load` requests the same structural entry metadata check and never executes module code.
  `install`, `update`, `rollback`, `registry install` and `registry update` stage packages through
  the same data-only inspection; no package code executes during a package mutation. The next
  launcher startup still loads an admitted module as trusted in-process code.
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
- Isolated modules run command handlers in a worker process, but registration and product
  contributions still run in the host: this is not a sandbox. One module generation uses one
  collectible `AssemblyLoadContext`, so modules can share private dependencies; unloading is
  all-or-nothing and modules in one generation remain able to see each other's types and services.
  A running daemon drains command and operation sessions, swaps to a fresh generation and unloads
  the old context in the same process. A one-shot CLI process exits instead. The unload is a GC
  boundary, not a guarantee that an object graph with an external root disappears; on Windows a
  DLL mapped by the old generation can still prevent an in-place update until collection completes.
  Registry installs and updates resolve dependency ranges, prefer an installed version that
  satisfies every range and otherwise upgrade an out-of-range installed dependency to a compatible
  offer. The lockfile is an explicit restore snapshot, not a general-purpose package manager.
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
  The operation ledger and attach/replay do: kernel work stays in the durable journal, and command
  sessions persist summary, frames, error and exit code in product.db, so a restarted daemon lists
  and replays that history. A detached game session is not a command child: it has its own durable
  record, stays running across the restart, and is closed by pid reconciliation or `rl session
  stop`.
- One operation ledger: the C# daemon (`rl daemon run`) owns command execution, sequence-numbered
  event history and the merged operation list. The Rust `rookd` edge serves the desktop over
  loopback TCP and forwards every RPC to that daemon over a Unix socket or, on Windows, a private
  loopback endpoint record, keeping no store of its own; `rl ops list` and the desktop see the same
  operations.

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
  caller supplies the root, archive-prefix mappings and headless choices. It extracts zip/tar under
  the normal archive limits and hands the selected files to the deployment engine. 7z and RAR are
  refused at plan time (7z is read through SharpCompress under the same limits; RAR remains an
  explicit refusal). `rl content archive fomod` parses `fomod/ModuleConfig.xml` with explicit
  headless group choices and evaluates flag and game-version dependencies. `fomod-apply` verifies
  the plan hash and writes the selected sources through the deployment engine. A file dependency
  needs an installed-file inventory and is reported as unresolved rather than guessed; a FOMOD
  condition that needs that inventory is not applied.
- Install is a
  delegated `IContentApply`: the game owns the closure and package mutation, and a game without the
  capability returns `content.no-apply`. A game that also exposes `IContentDeployment` gets the
  platform's neutral ownership/plan/journal/backup engine; games without it are unchanged. Search
  accepts a source token, a one-based page and the instance's game version; a game that publishes no
  digest uses the observed-integrity cache and records the observed SHA-256, which is corruption
  evidence, not provider verification. Minecraft, RimWorld and Terraria implement apply; SS14 and
  Sunrise expose no user-content mutation path because their content is server/runtime state, not
  a user-owned mod profile. DRG manages the active profile, the content-addressed library and a plain
  `mods_P.pak` build. The optional `drg-mint` module, packaged separately from `drg`, supplies
  cooked-asset patches and the runtime file; the official package does not ship that plan or file. Terraria verifies a pinned `ContentSelection.Version` against the current
  Workshop catalog and refuses a mismatch instead of silently installing the current item.
- P2 content planning is additive and read-only: schema-3 collections expose ordered phases,
  optional choices, dependencies/conflicts and patch targets through
  `rl content collection plan`; `ContentSortPlanner` is a deterministic tier-aware topological
  order for an `IContentSortProvider`, including forced edges, incompatibilities and explicit
  conflict kinds; modules register neutral providers through
  `IModuleBuilder.AddContentSortProvider`, and `ContentKnownFileIndex` stores SHA-256 plus provider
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

- The desktop shell is an early test surface, not the supported interface. The CLI is the primary
  surface. The Linux bundle and package lifecycle are built
  and checked only when Flutter is installed; the gate skips that step, with a message, otherwise.
  The local-library collection renders at most 60 cards per page and asks for another page rather
  than mounting an unbounded grid; the command still materializes the full filtered list in memory.
  The Windows desktop bundle is built by `.github/workflows/windows.yml`, which also runs its
  analyze/unit tests, the real daemon↔edge↔Flutter transport contract, and a staged
  `app\rook_desktop.exe` start against `rook-launcher --background` that waits for an established
  loopback connection before it stops both processes. That start is a connection check, not a game
  launch. The macOS workflow runs `flutter pub get`, `flutter analyze`, `flutter test` and
  `flutter build macos --release` on Apple silicon; the resulting bundle is unsigned and not
  notarized, and the macOS desktop is not started here.
- The desktop client requires the daemon token file (first of `ROOKD_TOKEN_FILE`,
  `%LOCALAPPDATA%\rook\daemon.token` on Windows, `$XDG_RUNTIME_DIR/rook/daemon.token`,
  `$XDG_STATE_HOME/rook/daemon.token` or `$HOME/.local/state/rook/daemon.token`) and reports
  `DAEMON_TOKEN_MISSING` when none is readable; it cannot drive another user's daemon or a
  different runtime directory.
- Windows has a loopback daemon endpoint with a per-run token, a native `rl daemon start` path,
  a full native test suite and a desktop bundle whose analyze/unit tests and real
  daemon↔edge↔Flutter transport contract run in CI, plus a packaged desktop start that must
  establish a loopback connection to the staged launcher. `scripts/package-windows.ps1` assembles a
  per-user package with a native `rook-launcher.exe`, `rl`, `rookd`, base modules and the desktop;
  `installer/rook.iss` installs it under `%LOCALAPPDATA%\Programs\Rook` and supports the
  `/WAITPID=<launcher-pid> /RELAUNCH` in-place update contract. Product state lives under
  `%LOCALAPPDATA%\rook`, and only small configuration roams. A module whose files a running process
  still holds is renamed out of discovery on removal and deleted by the next process, instead of
  failing the remove. The package is unsigned until the release environment supplies an Authenticode
  certificate; there is no Windows update manifest, DPAPI/Credential Manager vault or full live game
  journey yet. The CI desktop start does not exercise a game client. macOS CLI/daemon sockets now have
  a native CI build and detached-daemon smoke, and its desktop bundle is analyzed, unit-tested and
  built unsigned; macOS desktop startup, signing/notarization, credential storage, packaging and
  native Steam/game client checks remain unverified.
- The signed update source is
  `https://github.com/rookstudio/rook/releases/latest/download/update.json`; the release workflow
  publishes `update.json` and `.sig` beside the signed checksums. The manifest names the archive
  SHA-256 and an optional desktop archive/digest. `rl update apply` verifies the CLI archive, runs
  the staged `rl --version`, swaps the CLI tree and retains the replaced tree for `rl update
  rollback`. `rl update desktop check|apply|rollback` does the same for the separate `rook/app`
  root; Settings can stage the signed bundle (`app.pending`), which the next `run.sh` launch swaps
  before Flutter starts. A running daemon is restarted only when it is idle, no operation is
  active and no game session is running, and the update is not daemon-hosted; otherwise the result
  reports a deferred restart and
  `rl daemon status` prints a `Skew` field when the daemon's launcher version or wire protocol
  differs from the CLI. Command-shaped requests from another daemon protocol generation are refused.
- The desktop shell has no tray icon, single-instance focus handoff, background updater or full
  localization yet; its
  copy is English and the shared prism_ui control strings are the only localization seam.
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
  `group=value` choices and plan hash. Providers get a compiled FOMOD/manual helper rather than
  rebuilding those parsers. `IBackupGame` covers the local launcher layout and `ICaptureSource`
  covers Steam's screenshot folder; there is still no verified game save root or netplay endpoint,
  so `ISaveGame`/`INetplayGame` are not claimed. Classic MelonLoader, UnityModManager, Northstar,
  GDWeave and Shimloader descriptors and rules ship; curated packs cover Backpack Hero, A Dance
  of Fire and Ice, Palworld and twelve more Shimloader games, WEBFISHING and Northstar.
  Compiled deployment callers can opt into the engine's per-file winner policy, and Recipes
  materializes the profile winner and shadows the losers. A separately
  shipped signed feed is managed as immutable generations with
  `rl recipe packs check/update/rollback`; activation is restart-scoped because cards are composed
  at module load. Thunderstore has no reviewed game-version compatibility source, so recipes
  truthfully reports the `latest` policy and keeps exact pins, loader requirements and file
  verification as its safety net (`FR-0119`).
- Steam and Library home cards are dynamic: each module registers an `IGameStatusProvider` on the
  shared `IGameStatusRegistry`, and every `rl status`/`rl overview` read re-queries it. Steam
  re-discovers the local library on a 5-second TTL (local file I/O, no network); `library.local`
  calls `repository.ListAsync` on every read, and the `library` core reads the registry plus its
  `library.overlay` store. An app installed or a recipe imported or removed while the daemon runs
  appears or disappears on the next read without a module reload.
  The desktop shell re-reads the overview and operation list on a bounded interval while the app is
  resumed, skips a tick during an active operation or an in-flight read, and cancels the timer on
  dispose; an external change appears without a manual refresh. There is still no change-push
  notification over the wire.
- Terraria is Steam-only: Steam owns its install, updates and process, and the launcher reports
  ownership as unknown and refuses a launch it cannot prove.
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
