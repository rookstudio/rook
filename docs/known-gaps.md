# Known gaps

This is the current, deliberately bounded behavior. A declaration is not a shipping feature until
production composition registers a backed operation and a test exercises it.

## Distribution

- Launcher publication is tag-triggered through `.github/workflows/release.yml`, and SDK publication
  through `.github/workflows/sdk-release.yml`. The launcher needs the `RELEASE_SIGNING_KEY` secret;
  the SDK uses NuGet Trusted Publishing with the `NUGET_USER` profile-name secret and a nuget.org
  policy. A machine without these can run the gate and build artifacts but cannot publish. Registry
  packages are still published manually through
  `rook-registry/scripts/release-registry.sh`. An expired or withdrawn registry release is handled by
  republishing the generated branch, not by deleting immutable release assets.
- The launcher has separate update, registry, module and revocation anchor slots; the official
  release currently points all four at the compatibility key whose public half is embedded
  (SHA-256 `f2c4b8bea365d725fddfa185b2466dc55281ebb6a34c23ceefbcb6b819f30f4e`). `RL_UPDATE_TRUST_KEY`,
  `RL_REGISTRY_TRUST_KEY`, `RL_MODULE_TRUST_KEY`/`RL_MODULE_TRUST_KEYS` and
  `RL_REVOCATION_TRUST_KEY` replace them independently, and the release workflow accepts optional
  `UPDATE_SIGNING_KEY`/`MODULE_SIGNING_KEY` secrets. Distinct official keys still require a launcher
  build carrying the new public halves; until then the private compatibility key signs all four roles.
- Revocations are a signed `revocations.json` on the registry branch, read with a jsDelivr mirror, a
  15-minute cache and offline grace. Withdrawing a version is a deliberate generator edit,
  re-signing and a registry release; the feed never changes as a side effect of publishing packages.
  A key compromise still needs a new launcher anchor, because the feed uses the same release key.
- Launcher, SDK and module versions are owned by their manifests and `Directory.Build.props`; do
  not repeat the numbers here. `scripts/release.sh check` is the one release-identity check and
  runs in the launcher gate. `ModuleContract.Version` is `2`: the contribution model changed (one
  `IGameStatus` per game through `AddGame`, a neutral `LauncherInstanceView`, typed launch refusals
  and seeded platform services), so a module built against contract 1 is refused before load and
  must be rebuilt. Kernel-contract additions remain additive and are covered by the approval lock.
- The gate writes `SHA256SUMS` and signs it only when `RL_RELEASE_SIGNING_KEY` is set. The release
  workflow requires that key; a local gate run without it is checksum-only. A signature proves the
  sums came from the release key, not that the `install.sh` that checked them is authentic. Obtain
  the sums through the release channel.

## Modules and trust

- The local library importers are read-only snapshots of another launcher's files. They do not run
  the source client, do not keep watching it, and do not overwrite an existing Rook id. Steam
  shortcuts and installed Steam apps are deliberately separate sources (`steam` and
  `steam-apps`); the Steam module remains the canonical `steam:<id>` surface.
- Online library metadata is opt-in and currently only supports Steam store records for entries
  imported from `steam-apps`. Heroic, GOG, Bottles and RetroArch scans use local files only; remote
  artwork URLs from those launchers are not fetched by the importer.
- Modules are trusted startup code in the launcher process. Signatures are admission control, not a
  sandbox: a module can read the launcher's filesystem, environment and network.
- A malformed command declaration is a registration diagnostic naming the plugin; that declaration
  loses its handler and the rest of the surface stays live. A module whose `Register` throws is not
  loaded, and the base CLI still runs. This is degradation, not isolation: admitted code remains
  trusted in-process code.
- `Re.Module.Contracts` and `Re.Module.Sdk` are packages, not isolation. Contracts owns the entry
  contract, conformance, product/account/share seams, progress and daemon submit contracts; Sdk is
  the full package with a compatibility shim for the old entry names. The gate packs both and
  compiles a consumer against each; `.github/workflows/sdk-release.yml` publishes `2.0.0` through
  NuGet Trusted Publishing using the configured policy, `NUGET_USER`, and `sdk-v2.0.0` tag.
  Isolated command execution is an execution mode in the
  host, not a second ABI; WASM or fully out-of-process registration would still be a separate module
  ABI.
- A module is one hand-written `ILauncherModule.Register`: commands are registered with
  `builder.AddCommand<TCommand, TInput, TResult>()` and their typed payload is named by the
  declaration's `PayloadType` string. There is no generator that derives the command surface or the
  payload registry from a schema; the built-in Dart/JSON payload registry covers the platform
  payloads, and a module payload is handed to a GUI as a raw map for the module's own adapter.
- Consent is enforced by the command handler, not by the platform. `ParamEffect`, `preflight`,
  `execution` and the generated form's authorization switch are catalog/presentation metadata; the
  command still has to refuse without `--allow-sources`, `--allow-launch` or `--yes`. A third-party
  command that ignores those flags is a module bug, not a platform rejection.
- There is no public contract for a third-party install or import provider: the local library's
  Lutris/Steam/Heroic/GOG/Bottles/RetroArch importers and installer engine live inside that module,
  and the host's `IImport<T>` binding is an internal plugin seam. A new provider ships in its own
  module rather than plugging into a shared provider registry.
- `Re.Module.Sdk` bundles `Re.Cli.UiKit`, `Re.GameKit` and `Re.Steam`, and the Minecraft module
  references the UI surface assembly directly. Progress rendering lives in `Re.Cli`; `Re.Product`
  carries only the progress contract and an injected `IProgress` seam. GameKit and Steam are
  compile surfaces, not host-shared assemblies: the loader treats them as module-owned, so each
  package carries the copy it was built against.
- `Re.Module.Testing` is a source/project-reference test host, not a standalone NuGet package;
  external scaffolds use conformance unless they add that project reference.
- A `signatureVersion: 2` signature covers every file in the module directory and the loader refuses
  an unlisted DLL; all official packages from `registry-2026-11-29.2` are v2. Version 1 stays
  accepted as `signed-entry-only`, including under pinned trust. Registry installs verify a
  whole-archive SHA-256 before extraction; a local directory install has no archive digest, so only
  v2 binds sibling files.
- `rl module verify` is trust-only: it checks manifest, compatibility, digest, signature,
  revocation and declared dependencies without loading the assembly. `install`, `update`, `rollback`,
  `registry install` and `registry update` do run the package's module code during staging
  validation, so installing executes trusted code even when deployment policy later refuses it.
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
  implement it, and `ComponentStore` forwards plain entities while refusing migrated component kinds
  so the component migration boundary is never bypassed. The local-library repository uses it, so
  two CLI processes cannot both create the same id or lose a launch-count update. A store that does
  not expose `IStoreAtomic` still falls back to the repository's process-local gate; third-party
  stores should implement the capability when they are shared by more than one process.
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

## Product behavior

- Shared profiles move by code, file or feed. There is no hosted discovery directory or account
  backend; a follower needs the owner to publish a new revision. Tracked daemon sync is the
  unattended path; a one-shot CLI process schedules nothing.
- Shared attachments are capped at 24 MiB total; worlds and large asset packs remain outside the
  feature.
- Plan-time metadata reads happen before a reconciliation capability exists and are outside the
  effect journal. The cache is rebuildable; the read is not a kernel effect.
- An interrupted operation is recovered and surfaced, not resumed from its middle: recovery
  reconciles effects, it does not replay the remaining plan.
- Writing reconciliation refuses a store and world on different volumes instead of silently
  copying. Relocate the store to the world volume.
- `IProcessSessions` owns module-started long-lived processes with captured output and stop, but the
  kernel's approved launch workflow still waits for the game and is cancelled with the command. A
  cross-process stop of a kernel-supervised launch is not implemented; a module that needs it must
  use its own durable session registry until the kernel exposes one.
- Live command children do not survive a core-daemon restart, and the child itself is not resumed.
  The operation ledger and attach/replay do: kernel work stays in the durable journal, and command
  sessions persist summary, frames, error and exit code in product.db, so a restarted daemon lists
  and replays that history.
- One operation ledger: the C# daemon (`rl daemon run`) owns command execution, sequence-numbered
  event history and the merged operation list. The Rust `rookd` edge serves the desktop over
  loopback TCP and forwards every RPC to that daemon over a Unix socket, keeping no store of its
  own; `rl ops list` and the desktop see the same operations.

## Desktop and platforms

- The desktop shell is an early shipping surface. The Linux bundle and package lifecycle are built
  and checked only when Flutter is installed; the gate skips that step, with a message, otherwise.
  The local-library collection renders at most 60 cards per page and asks for another page rather
  than mounting an unbounded grid; the command still materializes the full filtered list in memory.
  Windows and macOS bundles are not built or started on native runners here.
- The desktop client requires the daemon token file (first of `ROOKD_TOKEN_FILE`,
  `$XDG_RUNTIME_DIR/rook/daemon.token`, `$XDG_STATE_HOME/rook/daemon.token` or
  `$HOME/.local/state/rook/daemon.token`) and reports `DAEMON_TOKEN_MISSING` when none is
  readable; it cannot drive another user's daemon or a different runtime directory.
- Windows and macOS daemon sockets, credential storage, process supervision and packaging remain
  unverified; the manual desktop workflow is not a native acceptance run, and native Steam/game
  client checks are not in the gate.
- The signed update source is
  `https://github.com/rookstudio/rook/releases/latest/download/update.json`; the release workflow
  publishes `update.json` and `.sig` beside the signed checksums. The manifest names the archive
  SHA-256 and an optional desktop archive/digest. `rl update apply` verifies the CLI archive, runs
  the staged `rl --version`, swaps the CLI tree and retains the replaced tree for `rl update
  rollback`. `rl update desktop check|apply|rollback` does the same for the separate `rook/app`
  root; Settings can stage the signed bundle (`app.pending`), which the next `run.sh` launch swaps
  before Flutter starts. A running daemon is restarted only when it is
  idle and the update is not daemon-hosted; otherwise the result reports a deferred restart and
  `rl daemon status` prints a `Skew` field when the daemon's launcher version or wire protocol
  differs from the CLI. Command-shaped requests from another daemon protocol generation are refused.
- The desktop shell has no tray icon, single-instance focus handoff, background updater or full
  localization yet; its
  copy is English and the shared prism_ui control strings are the only localization seam.
- Linux Secret Service is required for online credentials; there is no plaintext fallback.

## Games

- Minecraft, Sunrise, Terraria, RimWorld and Valheim are separate modules in `rook-games`. Their
  hermetic journeys are in the games gate; live JVM/Steam checks remain opt-in and are documented in
  each game's README.
- Steam and Library home cards are registration-time snapshots: each module calls `AddGame` once
  per app or entry that exists when it registers. An app installed or a library entry imported
  after the module loaded appears in the next process, not in the current overview; there is no
  dynamically growing game-status registry.
- Terraria is Steam-only: Steam owns its install, updates and process, and the launcher reports
  ownership as unknown and refuses a launch it cannot prove.
- Sunrise's installer downloads and unpacks directly, and Steam-owned install/update/launch
  (Terraria, Valheim) is an external handoff. Those effects are not journalled, so kernel recovery
  does not reconcile or replay them; the module or Steam owns cleanup. Minecraft, Terraria's mod
  files, RimWorld and Valheim use the journaled path, including roots outside the kernel workspace.
  See the 2026-11-29 amendment in [`canon.md`](canon.md).
- Minecraft's plan and install path is proven against the gate's stub and an opt-in live client; a
  cold live run needs network, a display and a managed Java runtime.
- ReLib's own `DescribeNatives`/`ExtractNativesAsync` still key on the legacy `natives` map. The
  launcher's projection handles both LWJGL forms; the library follow-up is tracked upstream.

## Deliberate non-goals

- No game-specific compatibility layer for store DRM or anti-cheat.
- No hosted launcher account, telemetry service or profile directory.
- No claim that a signed module is sandboxed.
- No release claim for a platform that has not been built and started on that platform.
