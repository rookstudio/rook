# Known gaps

This is the honest inventory behind the terminal-first product and its desktop surface. A declaration or domain model is
not a shipping feature until production composition registers a backed operation.

## Product experience

- **Shared profiles transfer by code, file or feed, not by a launcher service.** The codec is
  self-contained, and a feed is a file/folder/static URL the owner republishes; there is no
  discovery directory, account system or hosted backend by design. A follower therefore needs the
  owner to publish or send each new revision, or the owner needs a cloud-synced folder/static host.
  `rl share sync` is the automatic path: the desktop shell's daemon runs a tracked-profile check
  every fifteen minutes and applies newer revisions under the consent recorded at follow time. A
  one-shot CLI process does not schedule work; run `rl share sync` or keep the daemon running for
  unattended updates. Local edits stop an automatic apply unless the profile was followed with
  `--force`; there is no interactive per-file merge. `rl share refresh` recaptures the whole target
  rather than accepting a partial patch. Attachment bytes are capped at 24 MiB total, so worlds and
  large custom asset packs stay outside the feature. A game adapter may be unable to fetch missing
  content (RimWorld reports missing mods instead of downloading them), and user-owned configs travel
  only when the capture opted in.

- **Terminal image previews are bounded, optional decoration.** PNG, JPEG, WebP and the other
  formats supported by SkiaSharp render from their first frame. Files over 4 MiB or dimensions
  over 4096 pixels per side are refused before allocating a pixel buffer; malformed or unsupported
  images fall back to the existing procedural tile or text. The decoder is SkiaSharp with its
  Linux no-dependencies native bundle, not ImageSharp: the latter's vulnerability fixes require a
  license-key-gated release build. The single-file publish smoke cold-loads the bundled native
  raster support and verifies a generated PNG. The native bundle's license and third-party notices
  are embedded in `Re.Cli.UiKit`, so they remain inside the executable rather than loose sidecars.
  Skin lookups also bound network bodies: 64 KiB for the profile document and 4 MiB for a texture,
  enforced while streaming even when Content-Length is absent or understated. Failed cache writes
  clean up their temporary files, and caller cancellation remains observable rather than becoming
  an unavailable preview.

- **Instance launch settings are configurable and reach the JVM.** `instance configure` sets an
  instance's memory (`--min-memory`/`--max-memory`, in MiB), window (`--width`/`--height`, and
  `--fullscreen`/`--windowed`) and auto-join server (`--server`/`--port`). Every value is optional
  and leaves the others untouched, an empty `--server` clears the auto-join, and `instance show`
  reports the settled values alongside the Java policy. The launch path turns these into the JVM
  heap bounds and the game's own window and server flags through ReLib's shared `LaunchOptions`
  translation — the same one ReLib's context builder uses — so a configured heap or resolution
  actually reaches the process rather than being stored and ignored. `instance configure` now also
  takes `--jvm-args` (a whitespace-separated list of whole JVM argument tokens, appended after the
  heap bounds so a user value overrides a default) and `--env` (a comma-separated list of
  `NAME=VALUE` pairs); the JVM tokens ride the context's extra-argument slot into the command line,
  and the environment reaches `ProcessSpec.Environment` through ReLib's generic `LaunchOptions.Environment`,
  applied at the supervised process boundary. Because the CLI has no repeatable option, `--jvm-args`
  and `--env` each replace the whole set and an `--env` value cannot itself contain a comma.
  `instance configure` also sets pre-launch and post-exit shell hooks (`--pre-launch`/`--post-exit`,
  an empty string clears one), and they run as declared, journalled, capability-granted kernel steps
  — not ReLib's default `SystemShellRunner`, which shells out below the kernel's supervised
  boundary. Each hook is a sibling step of the same launch operation: the ecosystem tokenizes the
  configured command into the platform shell (`/bin/sh -c` on Linux, `cmd /c` on Windows), the
  workflow gives it its own `StepEnvelope`, capability grant and single-use process boundary, and it
  is journalled (intent then outcome) exactly like the game. A pre-launch hook gates the launch: a
  non-zero exit aborts before the game process is created and no post-exit hook runs. Post-exit hooks
  run only once the game actually started; a failing one makes the launch unsuccessful but does not
  unstart the game. A hook deliberately carries no launch secret, so the game's scoped credential
  never reaches it. The honest limit, surfaced as the launch's caveat and consent text: unlike the
  game, a hook is not sandboxed to the instance's storage boundary — it is the person's own
  command, run with the game's working directory and environment, and containment for `sh -c` is
  minimal (journalled, sequenced and cancelled with the launch, not confined).
- **Managed Java is proven end to end against both the canned description and a live vendor.**
  Production registers `java list`, `java select`, `java install`, and `java doctor` over a
  reconciliation workflow, and a gated acceptance journey installs a runtime on a machine that has
  none: it fetches an archive from a declared host under the publisher's digest, projects it into a
  confined content-addressed tree inside the instance, and launches exactly that projected
  executable. Only the network runtime description is substituted by a canned resolver in the gated
  journey. The opt-in `scripts/check-minecraft-live.sh` closes the live half: it fetches Temurin 17
  from the real vendor, projects 3766 files into the confined generation, runs the projected
  `bin/java -version`, launches the assembled 1.20.1 client, reaches LWJGL and closes the real window
  with exit code 0. It needs network, a display and about 900 MiB, so it stays outside `gate.sh`.
- **The gated launch tests run a stub in place of a JVM; the live client is a separate opt-in.**
  Every acceptance launch drives a script that records its argument vector and exits, so the suite
  proves the platform's half — the process the kernel starts is the one ReLib assembled, at the paths
  the realm materialized, and its exit code returns through the stack. `check-minecraft-live.sh` joins
  that half to a real JVM and display: it installs real Temurin, launches 1.20.1, observes `Setting
  user`/`LWJGL`, sends `WM_DELETE_WINDOW`, and requires exit code 0. It stays outside the gate because
  a build machine cannot be assumed to have network, a display, `xdotool` and a C compiler.
- **Version catalog refresh governs a stored catalog and invalidates the engine's index cache.**
  Production now registers `version refresh` alongside read-only `version list` and `version show`.
  Refresh is gated by explicit `--allow-sources` consent, reads the metadata source live once to
  prove reachability, persists that resolved index as the governed catalog durable product state,
  then drops the on-disk index the engine's install and launch paths revalidate against, so a version
  published since the last fetch is picked up on the next operation rather than after the one-hour
  index lifetime lapses. An unreachable source fails the refresh before either the governed catalog
  or the cached index is touched, so an installed instance stays launchable — and now listable —
  offline. `version list` and `version show` read the governed catalog once one has been stored:
  what a listing shows changes exactly when a person refreshes it, not on the source's own cache
  lifetime, and a listing needs no network after the first refresh. Versions and loaders are
  projected from the stored index by the same pure logic a live read uses, so a governed listing
  equals what the source served at refresh time. A loader listing projects the catalog once and
  emits one row per loader release with its declared Minecraft version, range, or `all versions`;
  `--minecraft VERSION` narrows it by compatibility. Before the first refresh a listing falls back
  to a live source read, so the launcher is usable out of the box; the durable governance begins at
  the first `version refresh`.
- **Mods resolve from Modrinth, and from CurseForge when a key is configured; search is Modrinth
  only.** Production registers `mod search`, `mod add`, `mod list`, `mod enable`, `mod disable`,
  `mod remove`, and `mod update` (one mod with `--mod PROVIDER:PROJECT`, or every requested root at
  once with no target). `mod add --mod-version` pins one provider file id or version number; the
  canonical file id is stored with the requested root, survives enable/disable, and is cleared only
  by an explicit update, so `mod list` names the version that actually launches rather than only the
  root selector. Modrinth resolves pinned versions from its version metadata; CurseForge does
  the same through a governed provider that ships only when `RELIB_CURSEFORGE_API_KEY` is set (its
  API refuses an unkeyed caller), so `mod add curseforge:238222` resolves a numeric project id, maps
  each file's published SHA-1/SHA-256, exact size and typed dependencies, and refuses a file whose
  author opted out of third-party distribution (the API withholds its download URL) rather than
  install it on trust. The API read is keyed at plan time; the jar download from
  `edge.forgecdn.net` / `mediafilez.forgecdn.net` is keyless and consented like any other source.
  `mod search` now fans across both providers: Modrinth always, and CurseForge when its key is set,
  with a failing provider skipped so one unreachable source does not blank the results. Resolution
  is loader-agnostic (the resolver filters candidates by the instance's loader), and every loader now
  receives its mods: a knot loader (Fabric, Quilt) is pointed at the external content-addressed
  generation directory with an addMods property, while Forge and NeoForge — which scan
  `<gameDir>/mods` themselves and have no such property — get the generation projected into that
  directory as one immutable artifact-tree the apply replaces atomically, so the folder always holds
  exactly the active set with no stale jars. CurseForge's catalogue, mostly Forge and NeoForge, is
  therefore now deliverable. Still open: a version with no published digest is refused; the assembled
  Forge/NeoForge launch reads the projected folder but, like every loader, is proven against the
  gate's stub rather than a live JVM.
- **Publisher-owned modpack overrides are part of the repeatable plan; user-owned ones stay
  import-time-only.** An mrpack's `overrides/` and `client-overrides/` entries are admitted from the
  archive into the instance under their own digest at import, with the explicit consent user-owned
  storage requires. Import now stages them before the download pass, so the content store holds each
  under its own digest by the time the install plan names it. The repeatable plan re-materializes a
  publisher-owned override from the store by address alone (a fourth realm source family that reaches
  nothing outside the machine), so `instance repair` restores a publisher override deleted from a live
  instance without the archive present. An export of a generation carrying overrides writes them back
  as real `overrides/` entries read from that same store, so the round trip is complete; an export is
  refused only when the store no longer holds an override's bytes, which re-importing the pack
  restores. User-owned overrides land in sealed subtrees (`saves/`, `config/`, `screenshots/`,
  `resourcepacks/`), so repair deliberately does not overwrite a person's own edits there; a deleted
  user-owned override is restored by re-importing rather than by repair. An import now probes the
  materialized world for each override's target and marks the ones already present, so `--replace`
  consent is required to overwrite a real file on disk, not only one an inspection already declared.
  Whether a target pre-exists is instance-local and is deliberately excluded from the generation
  identity, so the same pack imported into a clean or an already-populated instance resolves the one
  same generation.
- **mrpack, Prism and CurseForge import and export.** `pack inspect` and `pack import`
  detect the format from the archive's marker file: a Modrinth `.mrpack` (`modrinth.index.json`), a
  Prism/MultiMC instance export (`mmc-pack.json` + `.minecraft/`) and a CurseForge pack
  (`manifest.json`) all resolve to the same `InspectedPack` shape and the same repeatable plan. mrpack
  and Prism resolve entirely offline: a Prism instance declares no remote downloads — its component
  list becomes the game and loader roots, and every file under its game directory is staged as an
  override addressed by its own digest. A CurseForge pack names its files only by `projectID`/`fileID`,
  so resolving each to a governed download is one CurseForge API read at plan time (the file's
  published SHA-1/SHA-256, exact size, name, and the owning project's class id, which decides whether
  it lands in `mods/`, `resourcepacks/` or `shaderpacks/`); a file whose author opted out of
  third-party distribution is a conflict rather than a silent drop. That network reach is why CF
  inspect and import are gated by explicit `--allow-sources` consent and need `RELIB_CURSEFORGE_API_KEY`
  (the API refuses an unkeyed caller), whereas mrpack and Prism need neither. CF's catalogue is
  mostly Forge and NeoForge, whose ModLauncher tier scans `<gameDir>/mods`; a pack stages each mod
  file into `mods/` (class 6), a resource pack into `resourcepacks/` (12) and a shader pack into
  `shaderpacks/` (6552), so a CF Forge or NeoForge pack's mods are delivered by the same directory
  scan the mod command relies on — the earlier caveat, that only knot loaders received pack mods, no
  longer holds. The one unproven step is the shared live-JVM gap: the assembled command is checked
  against the gate's stub, not a real client start. Export writes all three formats — `pack export --format mrpack|prism|curseforge`,
  default mrpack — each deterministic and re-importable by its own inspector, with the embedded
  bytes read from the content store by the digest the generation fixed. Honest limits: a CurseForge
  export names files by `projectID`/`fileID`, so a generation carrying a Modrinth-sourced (or any
  non-CurseForge) download is refused with the offending files named rather than given a fabricated
  manifest; and a Prism export is a byte bundle, so its own inspector reads every download back as a
  staged override (an equivalent generation, not the identical one).
- **The product doctor probes eight areas.** Production registers `doctor` over eight read-only
  probes — an effect-journal probe for unclosed intents, a storage-capacity probe, a product-state
  probe for database presence and schema support, a metadata-cache probe for cache-root presence, a
  vault-availability probe that resolves the client on `PATH` without touching a secret, and three
  ecosystem probes the Minecraft plugin's read-only instance projection supplies: instance-storage
  for outdated layouts and interrupted installs, java-runtime for a pinned explicit target that is
  absent on disk, and content-generation for desired mod or pack content not yet applied — plus
  `instance repair` over the ordinary desired plan. The ecosystem probes read derived, surface- and
  application-neutral facts only, never the ecosystem's descriptor shape. The java-runtime probe now
  also reports managed-Java install state — a resolved runtime an apply has not installed, and a
  managed selection that never resolved — from durable state alone, and the storage-capacity probe
  now also reports when the content store and the world are on different volumes. The doctor's
  read-only surface is a complete product diagnosis on Linux, where the mount table can be read.
- **An interrupted operation is recovered and surfaced, not resumed from its middle.** Production
  install, repair, and launch construct the full reporting path: the reconciler streams a
  settled-step count and declared bytes through the operation orchestrator, and the CLI draws a live
  stage/percent/bytes view with a smoothed speed and ETA on standard error, while `--json` carries
  the same typed result with nothing drawn. With the background daemon these operations outlive the
  CLI: a `--background` submit hands the work to the daemon and any later `rl attach` replays the
  operation's history and tails its live remainder. A durable in-flight ledger closes the crash gap:
  the daemon records each operation before its work touches the world and deletes the row at its
  terminal, so whatever remains after a restart is exactly what a crash interrupted. On start the
  daemon runs the kernel's effect-level recovery once and surfaces each interrupted operation as
  `recoveryrequired` in `ops list` and `attach`. What is deliberately not done is resuming a
  reconcile from its middle — that needs a checkpoint model inside reconciliation the kernel does not
  yet have; recovery reconciles the interrupted effects, it does not re-run the remaining work.
- **The desktop GUI is a shipping early surface, not a stable release.** The Flutter shell in
  `apps/desktop` drives the real `rl` core through `relaunchd`. Global pages cover accounts, doctor,
  the operation daemon and a raw command runner; every installed game gets a generated workspace
  from `rl overview` plus the `rl commands` declaration catalog, so modules are not hardcoded in the
  shell. Product commands expose typed payloads for the module domains, including the platform
  `doctor` result; legacy doctor root properties remain additive. The Modules page lists verified
  trust evidence and runs the non-executing `module audit`. What remains open is a stable packaged
  desktop release, Windows and macOS packaging, and a reusable `Re.Host`-level GUI host library.
  The daemon bridges prompt events and answers for streamed commands: a command
  can ask for a choice, confirmation, text or informational instructions, and the
  shell answers through `AnswerPrompt`. Bounded `RunCommand` remains
  non-interactive. See [`gui-contract.md`](gui-contract.md).
- **Online authentication ships public client ids but still needs provider access and a vault.**
  Production includes Microsoft and Ely.by device-code client ids, with optional overrides through
  `RELIB_MICROSOFT_CLIENT_ID` and `RELIB_ELYBY_CLIENT_ID` for a deployment's own registered clients.
  These identifiers are not credentials. Login and refresh require network access and Linux Secret
  Service; an unavailable or locked credential store is a named failure, never a plaintext fallback.
- **Launch refreshes a spent credential transparently.** An online launch rotates an expired — or
  about-to-expire, within a two-minute skew — Microsoft or Ely.by bundle before minting the launch
  secret, the same rotation `account refresh` performs, so a returning player launches without a
  manual step. Refresh runs only on an online, `--allow-launch` launch; a restart still never
  refreshes silently. When no provider adapter is wired, the vault is locked or unavailable, or the
  provider rejects the refresh, the launch falls back to the plain refusal telling the user to sign
  in again — an unrefreshable or still-dead credential is never launched with.

## Sunrise (formerly Horizon) ecosystem

- **rl owns install and prepare; horizon-launcher is not part of the product.** `rl sunrise install`
  downloads the public release archive directly, checks its published SHA-256 and extracts it under
  `relauncher/sunrise/versions`. `rl sunrise prepare` downloads the matching Minecraft version
  JSON, client/server jars, libraries and asset objects from Mojang, then runs the archive's
  `sunrise-prepare` tool. No `horizon-launcher` executable, JSON contract or account store is read
  or invoked.
- **The game is started directly.** `rl sunrise play` resolves
  `versions/<tag>/sunrise-client`, passes the prepared `--resources` folder and starts it only with
  `--allow-launch` through the kernel process boundary. `SUNRISE_HOME` selects the instance folder;
  a Microsoft session or `SUNRISE_PLAYER_NAME` completes the environment. There is no inner launch.
- **Online Play uses the shared account modules, not Minecraft.** `Re.Module.Accounts` owns login,
  selection and the scoped vault; `Re.Module.Accounts.Microsoft` supplies
  `minecraft:java-session`. Offline Sunrise works with no provider installed, and online Sunrise
  needs the Microsoft provider rather than either game module. Account code, capabilities and
  module boundaries live in [`accounts.md`](accounts.md).
- **The session is projected by rl.** A selected account's Minecraft Services token is read from
  the product vault, written with owner-only permissions, passed as `SUNRISE_SESSION_FILE`, and
  deleted after exit. `--offline` skips the account and session and uses the requested local player
  name. Ely.by advertises `minecraft:elyby-session`, not the Mojang session flavor, so it is
  correctly refused for online Sunrise while remaining usable by Minecraft.
- **Local instances are rl's own.** The default `sunrise` instance and named instances are stored in
  `instances.json`; each has a game folder for saves, options and local content. `create`, `select`
  and `remove` manage them. `mods` lists local `.smod` files only.
- **Preparation needs Java 25+ and public Mojang files.** `rl` finds a Java 25+ home (or downloads
  one from Adoptium) and caches Mojang metadata under `cache/minecraft`. The cache is rebuildable.
  The prepare step uses about 1.2 GB of downloads and needs network.
- **Port/pack instances are owned local copies, not shared state.** `sunrise import NAME --from
  PATH --kind port|pack` copies the source game folder into `instances/<id>`; the source launcher's
  data is never linked or modified. Duplicate ids/names, non-empty targets, reparse points and a
  source inside the launcher root are refused, and a failed copy rolls the target back. Imported
  copies launch like own instances; mod projection/conflict merging is not attempted.
- **Sunrise snapshots, local packs and server preview are claimed; a remote browser and a supervised
  server are not.** Local `.smodpack`/`.pack`/`.zip` archives are listed by `sunrise packs`; server
  startup is preview-only via `sunrise server command`, which names the selected build's entrypoint
  and refuses when it is absent. `present`/`contain` still describe the local instance.

## Minecraft ecosystem

- **Vanilla, Fabric, Quilt, Forge, NeoForge and LiteLoader instance loaders are accepted.** Each
  non-vanilla loader requires an explicit loader version. The instance resolver pins the loader
  component like any other metadata root, and the engine assembles the launch on the tier the
  loader's own metadata declares — the engine dispatches on tier, not loader identity: Fabric and
  Quilt through the vanilla knot tier (the engine contributes the shared `net.fabricmc:intermediary`
  mapping for either knot main class), LiteLoader and legacy pre-ModLauncher Forge through the
  LaunchWrapper tier (`--tweakClass`), and modern Forge and NeoForge through the ModLauncher tier
  driven by ForgeWrapper. The ModLauncher path plans the loader jar, ForgeWrapper and the installer
  toolchain onto disk and resolves `-Dforgewrapper.installer` to the installer jar inside the
  instance; an acceptance journey installs and launches a NeoForge instance end to end against
  hermetic fixtures. Mods install for every accepted loader: a knot loader reads its content-addressed
  generation through an addMods property, while every loader that scans `<gameDir>/mods` itself (Forge
  and NeoForge on both eras — they share the `net.minecraftforge`/`net.neoforged` uids — and
  LiteLoader) gets the generation projected into that directory as one immutable artifact-tree. The
  catalog now marks every loader it maps to a ReLib tier as supported, so `version list` shows them
  without `--unsupported`. The gate still proves the assembled command rather than a real JVM start,
  but the opt-in live suite has now exercised every tier against a real Java: vanilla 1.21.1 (LWJGL-3
  natives, twice back to back), vanilla 1.7.10 (LWJGL-2 `natives` map, legacy assets, Java 8), Fabric
  1.21.1 (knot), NeoForge 1.21.1 and modern Forge 1.20.1 (ModLauncher via ForgeWrapper), legacy Forge
  1.7.10 and LiteLoader 1.10.2 (LaunchWrapper, Java 8) — each reached the main menu and shut down
  clean. The one combination that fails is LiteLoader 1.12.2-SNAPSHOT, and the cause is upstream, not
  ours: its jar 302-redirects to `redirector.liteloader.com/snapshot/1.12.2-SNAPSHOT/jar`, which
  returns HTTP 500, and its `mixin 0.7.4-SNAPSHOT` 404s, so no bytes exist to hash — the fail-closed
  digest policy correctly refuses an artifact it can neither promise nor download. LiteLoader release
  builds (1.10.2) install and launch. A loader with no ReLib metadata source (e.g. Rift) is genuinely
  unsupported and refused with a message naming the supported set; Modrinth publishes no LiteLoader
  facet, so LiteLoader mod search answers from CurseForge only.
- **Some published metadata remains intentionally unsupported.** An artifact without a published
  digest is refused rather than installed on trust. The two pre-1.8 asset layouts —
  `AssetLayout.Virtual` (a `legacy` index) and `MapToResources` (a `pre-1.6` index) — are now
  materialized under their published names (into `assets/virtual/{id}` or `resources`), and the
  launch points `--assetsDir` at that same root, so those versions install and launch rather than
  being refused. The hermetic fixture coverage must not be advertised as every Minecraft version
  working.
- **Native projection verification is accelerated by a durable tree digest.** The derived native
  tree is immutable, journalled, and traversal-safe, and its promise still stores the extraction
  recipe (so recovery needs nothing else). A commit and a full verification now also record the
  tree's canonical flat digest in a `projections/` directory beside the journal; the next
  satisfaction check hashes only the visible tree and returns Match when it still hashes to that
  record, without reopening a single source classifier jar. The record is a fail-safe accelerator:
  it may only ever short-circuit to Match, and an absent, stale, unreadable, or non-matching record
  costs one full verification, never correctness — a tampered output hashes differently and falls
  through to the mismatch verdict. The sibling artifact-tree projection (mods/runtime) carries the
  same acceleration: a commit and a full inspection record the tree's canonical nested digest (root
  mode, then every entry as {path, directory flag, mode, and for a file its sha256}), and the next
  check hashes only the visible tree rather than re-expanding every source archive. The ledger is
  swept during kernel recovery: every record whose target is gone is collected, under either
  projection resolver, so the accelerator's footprint tracks live projections instead of growing
  with generations (`Re.Kernel.Tests/ProjectionOrphanTests`).
- **Native extraction covers both native representations.** The projection extracts the LWJGL-2 era
  form (a parent library with a per-OS `natives` classifier map) and the modern LWJGL-3 form
  (standalone libraries whose coordinate carries a `:natives-<platform>` classifier and no `natives`
  map, as Mojang 1.19+ publishes). Missing the modern form left the tree empty, so at launch the game
  self-extracted its `.so` into the immutable projection directory and the next launch refused it as
  a projection mismatch; a live 1.21.1 launch surfaced this and `NativeProjectionTests` now guards it.
  The equivalent gap still stands in ReLib's own `DescribeNatives`/`ExtractNativesAsync` (they key on
  the `natives` map only), which the launcher does not use for the projection — a general follow-up.
- **The download file set comes from ReLib, and no coordinate arithmetic is duplicated any more.**
  Libraries, the client jar, the asset index and every asset object are transcribed from ReLib's own
  `DescribeInstallAsync`/`InstallPlan` (relative paths, digests, and the legacy-asset materialization),
  so the launcher no longer re-derives that set or parses the asset index itself. The native-projection
  step is still assembled launcher-side from the resolved profile — deliberately, so the launch can
  recompute the same immutable native target with no asset-index fetch (natives need none) rather than
  consuming `InstallPlan.Natives` — but it now computes nothing ReLib does not own: the Maven relative
  path and the classifier coordinate go through the public `MavenCoordinate`, and classifier selection
  through the public `NativeLibrarySpec.ResolveClassifier`, one shared implementation each. What is
  left is structural, not a duplicated mapping: obtaining the native sources from a described plan
  would need the native target to be durable rather than recomputed at launch.

## Platform mechanism

- **Local bytes enter a realm only from an archive, through a fetch.** `LocalArchiveFetcher` admits
  one entry of a local archive as a bounded, digest-verified read, which is how an mrpack's overrides
  cross the boundary. A loose file the person points at - a hand-downloaded jar with no archive
  around it - still has no source that reads it, so admission is scoped to an archive entry rather
  than any path on disk.

- **Plan-time metadata access precedes kernel effect handles.** Minecraft must read publisher
  metadata before a reconciliation plan exists. The supplied transport checks declared hosts, but
  these reads and their cache are outside a plan capability and the effect journal.
- **The unused governed-metadata transport was removed.** `Re.Application.Metadata` and the body
  read/write half of `LocalMetadataCache` had no production caller; production metadata reads go
  through ReLib's transport. The cache-root `InspectHealth` probe remains for the doctor. Removing
  the bundled API bumped `Re.Module.Sdk` to 2.0.0 rather than leaving dead enforcement-shaped code.
- **Redirect destinations are authorized but not journalled.** Each hop is checked against granted
  source consent before it is requested. The durable outcome records the declared address, not every
  reached address.
- **User-data seals come from ecosystem declarations.** Reconciliation, launch and snapshot read
  `IStorageBoundaryProvider.SealedSubtrees`; snapshot restore is confined to those roots. A negative
  `SnapshotRestoreConfinementTests` fixture proves an outside target is refused.
- **Barrier concurrency is bounded and adaptive between barriers.** The reconciler keeps the
  conservative `BarrierPolicy.MaxConcurrency` ceiling, samples completed-step duration, and lowers
  or raises the target within that ceiling for the next barrier. It never changes the worker count
  of an in-flight barrier. Every intent is journalled before the first effect and cancellation
  still stops claiming new work.
- **The content store is collected by an over-approximating sweep with a fail-closed accelerator.**
  `store collect` reclaims every stored blob no installed instance's plan, durable
  pack/mod/managed-Java desired state (both the Active generation and the Pending one), or snapshot
  still names. It is a dry run that reports what it would reclaim until `--yes`, and fail-closed: if
  the reachable set cannot be fully derived — a cold metadata cache with no network, an instance
  whose plan will not resolve — it deletes nothing, because a blob wrongly judged unreachable is
  worse than a cache that never shrinks. A durable key over the metadata tree, instance descriptors,
  desired-state generations and snapshots lets an unchanged repeat skip planning; any key mismatch,
  unreadable cache or failed hash falls back to the full sweep, so a stale entry can never delete a
  reachable blob.
- **Equivalent bytes promised under different digest algorithms cost one copy where the filesystem
  can share it.** Store keys still preserve the publisher's digest currency — the same bytes named in
  sha1 and in sha256 remain two addresses, because a promise must be verifiable in the currency it
  was made — but admission now hashes an incoming file under every known algorithm in one read pass,
  and when an equivalent blob is already held under another algorithm it publishes the new address as
  a hard link (or clone) of those bytes rather than a second copy. On a filesystem that can neither
  link nor clone the fallback is still an independent copy, so the guarantee is best-effort, not
  absolute.
- **No sandboxed out-of-process step executor exists.** Child game processes cross the supervised
  `IProcessStarter` boundary; reconciliation steps and plugin code still execute in the host process.
  Launch supervision must not be presented as plugin isolation.
- **Game modules are startup-loaded, not sandboxed or hot-swapped.** `Re.Cli.App` discovers
  bundled modules beside the executable and user-installed modules under
  `$XDG_DATA_HOME/relauncher/user-modules`, then loads the listed assemblies into one in-process
  load context that shares the platform contracts. Optional signed manifests verify the entry
  assembly digest and ECDSA signature before load, and a pinned deployment refuses unsigned
  packages; there is no out-of-process isolation, online repository or hot unload. A module is still trusted code
  with the launcher's permissions, and its declared permissions are advisory. The composition
  does not publish the raw secret vault or a per-plugin vault factory through `ModuleServices`; a
  plugin reaches only its scoped activation-context view. Manifest `settings` scopes the
  deployment configuration a module can read. These are attenuation boundaries, not process
  isolation. A failed module is reported and the rest of the platform still starts.
- **Account provider modules are optional but trusted startup code.** The account core and offline
  identity live in `Re.Module.Accounts`; Microsoft and Ely.by live in separate modules. Signed
  manifests can be pinned, but there is no provider sandbox, install-from-repository flow or hot
  unload, and a provider module sees the account capability and credential interfaces. The account
  record has a primary `profileId` alongside the generic `profiles` map, and the former Minecraft
  skin preview is not part of the global account surface.
- **Presentation, containment and enumeration have generic commands.**
  Reconciliation, launch and snapshot description have generic surfaces; `rl present` drives the
  `re.vocab/presentable@1` verb for any conforming kind, `rl contain` drives the storage-boundary
  port for any ecosystem that exports one, and `rl list --kind KIND` drives
  `re.vocab/enumerable@1`. Minecraft claims all three: an instance's settings are described with the
  same fields `instance configure` writes, its writable root and four sealed user-data subtrees are
  visible without exposing a physical path, and its named instances enumerate through the generic
  verb. `rl kinds` lists every registered kind, the verbs it claims, and whether its ecosystem
  describes storage; ambiguous verbs require an explicit `--kind` rather than picking by registration
  order. `rl snapshot describe` drives the
  `re.vocab/snapshotable@1` verb for any conforming kind: Minecraft claims it and exports a
  describer, so the command and any third-party backup plugin receive the same plan — the four
  sealed user-data subtrees, a byte-exact restore promise, and the named exclusions with their
  reasons. Capture, restore, list and delete remain product commands: the verb deliberately
  describes coverage without prescribing storage, because a foreign ecosystem's bytes may live
  behind a custodian or DRM. Restore is additive — it overwrites the snapshot's files and recreates
  deleted ones, always taking an automatic pre-restore snapshot first, but does not delete files
  added since the snapshot; it is confined to the instance's own sealed subtrees and gated by
  `--yes`. A snapshot's blobs are reachable while its manifest names them, so `store collect`
  (below) reclaims them only after the snapshot is deleted.
- **The store must share a volume with the world for effect plans.** The default workspace
  construction does so. A realm now reports the observed volume relationship, and reconciliation
  refuses a writing plan with `reconciliation.cross-volume` before any effect when the store and world
  differ, rather than silently copying. Unknown volume information is not treated as a mismatch; the
  doctor still reports the boundary where the mount table is readable.
- **Enforcement is measured on Linux.** Filesystem containment, process behavior, Secret Service,
  and release packaging are not verified as a Windows or macOS product contract.

## Command surface

- **Product and legacy surfaces coexist.** Account and named-instance commands are the product path.
  `game`, generic `plan`, generic `launch`, `journal`, and `kernel` remain lower-level diagnostic or
  compatibility commands. Their subject ids must not be used to describe named-instance storage.
- **A global `--game` cannot appear anywhere in argv.** A command-specific `--game` option must be
  placed where its descriptor declares it.
- **Only genuinely-closed CLI sets are enums.** A closed parameter (`--loader`, `--format`) is a CLR
  enum: its lowercase member names travel on the declaration as `EnumValues`, become the descriptor's
  `AllowedValues`, and so surface in generated help and completion. Respect matches the set
  `OrdinalIgnoreCase` at bind time and hands back the declared spelling (a truly out-of-set value is a
  usage error with a did-you-mean). A plugin-contributed open set — notably `--kind` on the kernel
  `plan`/`launch` surfaces — is not an enum: it completes through two aspect-specific completers
  (`ReconcilableKindCompleter` for `plan`, `LaunchableKindCompleter` for `launch`) over the live
  `SubjectKinds` registry, so a verb is only ever offered the kinds it can route to.
- **Only admitted commands reserve handlers and synthesized groups.** The surface reuses Respect's
  descriptor validator and first-valid-id rule before claiming a handler or ancestor path. Invalid
  declarations still reach the catalog's attributed diagnostics, but cannot leave empty groups,
  block a valid descendant, or replace an accepted command's handler. Synthesized group ids avoid
  both real command ids and other group ids, including namespace/path splits that flatten to the
  same identifier (`Re.Cli.Tests/CatalogAdmissionTests`).
- **Modules load before the catalog and host are built.** `ReCliApplication` takes one snapshot of
  the plugin set and synthesizes parents once. Installing, enabling or unloading a module while the
  process runs is not supported; a restart is required. Module command roots are declared as data,
  so the CLI no longer hardcodes product group names.
- **A handler-only machine-mode failure may be silent on standard error.** It is present in the JSON
  `diagnostics` envelope, but redirecting JSON output can hide it from a person.

## Durability and packaging

The product store and kernel journal are separate durable SQLite databases. The product database is
XDG-aware and uses WAL plus full synchronous writes. The crash harness proves intent/effect ordering,
recovery, and typed closure under process death; it is not a power-loss durability rig and must not be
cited as one. Online credentials live in Linux Secret Service behind opaque references, not in the
product database.

The base release archive contains a self-contained single-file Linux x86-64 `rl` plus the platform
`modules/` directory. Game modules are separate `artifacts/game-modules/<id>-<version>.tar.gz`
packages; the smoke test starts the base without games, installs every generated game package into
the user module root, creates an offline account, cold-opens SQLite and verifies named-instance
persistence across processes. Removing a module removes its commands without changing the core
binary. Packable libraries remain separate: cross-repository Respect.CommandLine project references
must become package references before publishing `Re.Cli` as a library.

- **A module manifest signs its entry assembly, not every private dependency.** Platform contracts
  are stripped from packages and come from the host, but game-private libraries such as `Re.Steam`,
  `Re.Eco.*` and `ReLib*` are loaded from the package without an individual digest check. The signed
  index binds only `module.json`. A deployment that accepts untrusted packages should use a pinned
  trust key and verify the whole package archive out of band until a per-file manifest is added.
- **Module install validates in the running process.** Replacing a game module while its previous
  version is loaded relies on idempotent contribution registration (shared-profile adapters and
  similar registries). A module that mutates host state directly during `Register` can make its own
  replacement fail validation; such a module must make registration replay-safe.

## CI reproducibility

`.github/workflows/ci.yml` invokes the full gate and pins Respect.CommandLine at
`0a45aeacd62b82af1cec381510bc1ce85d1f3e7e`. It cannot reproduce the tested source graph while
launcher-core uses `REPLACE_WITH_CORE_COMMIT` and ReLib uses `REPLACE_WITH_RELIB_COMMIT`. Both must
be replaced by the exact tested, published commit SHAs. The blocker is those two unavailable revision
pins; it is not an invitation to substitute moving branches.
