# Non-standard game integration: friction register

Status: living document, opened after the Terraria/tModLoader integration.

Baseline: commit `0640cdf`, the first game module that is not Minecraft. Terraria is a Steam-only,
externally installed game with no launcher-managed instances, a second app (tModLoader), and a
Workshop mod surface. The integration added eight commands, a Steam discovery layer, a
tModLoader ecosystem layer, unit tests, a packaged desktop build, and no game-specific Dart code.

This document records every friction point found while adding that game. It is intentionally
broader than the Terraria module: each item describes a platform seam that the next non-standard
game would hit too. Items are ordered by theme, not by implementation order; the priority and
roadmap sections say what to do first.

Status vocabulary:

- `resolved` - implemented with tests; the next game inherits the seam.
- `partially resolved` - the main surface is shipped, but a named part remains.
- `worked around` - shipped, but through a special case or a limitation.
- `open` - not implemented; affects the next game.
- `blocker` - prevents a safe or supportable third-party ecosystem.
- `risk` - works today, but depends on an external behavior or an untested platform.
- `decision` - a product choice is needed before implementation.

## What already held

These are the parts of the architecture that made the integration possible and should not regress:

- The core and the GUI contain no game names. Terraria appears because its module is discovered,
  not because Dart, gRPC, or the CLI was edited.
- `rl commands` is a real discovery seam. The GUI generated the Terraria workspace, the edition
  enum selector, the mods form, and the consent checkboxes from declarations.
- Readiness-only games are representable. `TracksInstances=false` avoided inventing fake instances.
- Module publish is filesystem-discovered from `modules/*/module.json`; adding a game did not edit
  `gate.sh`. The release gate now publishes game modules as separate packages, starts the base
  game-free, and installs those packages into the user module root.
- Product results and progress frames are surface-neutral. The same command works in plain text,
  `--json`, the daemon live log, and the GUI result card.
- An external-platform layer can be added without changing the host. `Re.Steam` is a separate
  game-neutral library; `Re.Eco.Terraria` is game logic; `Re.Module.Terraria` is the product surface.
- Steam content was never copied into launcher-owned storage. The module reads Steam manifests and
  writes only tModLoader's `enabled.json`.

## Progress log

- **2026-11-26, protocol v4:** added `GameCapabilities`, `InstallState`, and `InstallDetail` to the
  overview; the GUI now suppresses instance/account sections by capability. Terraria declares no
  launcher instances or accounts, Steam-owned install/launch, Workshop mods.
- **2026-11-26, Steam truth:** `StateFlags` is mapped to `not-installed`, `queued`, `installing`,
  `update-pending`, `installed`, `files-corrupt`, or `unavailable`; readiness uses that state.
- **2026-11-26, mod safety:** `enabled.json` writes refuse while a tModLoader process is running.
- **2026-11-26, consent:** command flags can carry `ParamEffect`; the catalog and generated form
  show network/process/write/delete effects.
- **2026-11-26, reconnect:** `relaunchd` retains bounded event history and 32 completed operations,
  lists them through `ListOperations`, and replays `WatchEvents` from a sequence.
- **2026-11-26, SDK:** `Re.Module.Sdk` is a one-reference external facade with
  `ModuleConformance.Inspect`; `samples/Re.Sample.ExternalModule` builds against it and loads
  through the real module loader. Contract version 3 is current; version 2 moved the module host
  types into the SDK assembly. It is not a sandbox.
- **2026-11-27, trust boundary:** `ModuleContract.Version` is 3. `ModuleServices` no longer
  publishes the raw `ISecretVault` or a per-plugin vault factory, so a plugin reaches only its
  scoped activation-context view. Manifest `settings` scopes `ModuleOptions.Configuration`, and
  module list/audit/install plus the Modules page state that signatures are admission control, not
  a sandbox. This is attenuation, not process isolation.
- **2026-11-26, Steam client:** `SteamClientProbe` reports running/stale/missing from the pid file;
  `SteamOwnershipState` reports ownership as explicitly unknown because local Steam files describe
  installation, not licenses or family sharing. A launch refusal remains authoritative.
- **2026-11-26, process boundary:** a fake Steam executable test covers the real
  `ProcessSteamCommandRunner` argument/stdout/stderr/exit path.
- **2026-11-26, signed manifests:** optional `sha256` + ECDSA P-256 signature fields, pinned vs
  permissive policy, and `RL_MODULE_TRUST_KEY`; signing is verified before assembly load. Module
  installation/rollback is still a manual folder copy.
- **2026-11-26, durable operations:** terminal operations and their bounded event history survive
  a daemon restart; a running record is corrected to `interrupted`. Live children still do not
  survive the daemon.
- **2026-11-26, local distribution:** `rl module list/verify/install/remove` stages and validates
  a directory package with the startup loader and trust policy, then moves it under the module
  root. `--replace` and `--yes` are explicit; no hot load. There is still no online index,
  dependency resolver or rollback.
- **2026-11-26, acceptance:** a fake Steam journey covers install, launch and Workshop download
  through the process seam; the real client status was checked with `rl terraria status`.
- **2026-11-26, packaging:** the Linux package is verified; `docs/packaging.md` records the
  Windows/macOS commands and the still-untested native-runner gaps.
- **2026-11-26, SDK boundary:** the module host contract moved into `Re.Module.Sdk` (version 2),
  the SDK package bundles its contract assemblies, and an external consumer builds from the package
  alone. `Re.Modules` now carries only loader/trust/deployment, not the module host contract.
- **2026-11-26, trust audit:** `LoadedModule.Verification` records unsigned/digest-only/signed;
  `module list` exposes verified trust evidence and permissions; `module audit` verifies installed
  manifests without loading module code and reports findings, exiting non-zero on a policy failure.
- **2026-11-26, execution metadata:** `CommandExecution` travels through `CommandDeclaration` and
  `launcher.commands` as `standard`, `read-only`, `long-running` or `external-handoff`; forms show
  the routing badge and the Modules page uses the catalog commands.
- **2026-11-26, Modules GUI:** a basic Modules page lists installed modules with trust/permissions
  and drives install/verify/remove through the declared catalog; it requires a restart after
  install/remove and never hot-loads.
- **2026-11-26, verified module list:** `module list` runs the non-executing manifest audit and
  reports the evidence it actually verified, so a manifest that declares a signature but fails its
  digest is no longer labelled signed.
- **2026-11-26, Modules trust audit:** the Modules page runs `module audit` on demand and shows each
  verification verdict plus findings, without loading module code.
- **2026-11-26, typed doctor:** `doctor` now carries `LauncherDoctorView` at `data.payload` while
  keeping the legacy `healthy`/`truncated`/`diagnostics` root properties; the Tools page reads the
  typed payload first and falls back to the old shape.
- **2026-11-26, SDK package gate:** `scripts/check-sdk-consumer.sh` packs the SDK and builds a
  throwaway package-only consumer; `gate.sh` runs it, so a bundled contract cannot silently go
  missing from the public artifact.
- **2026-11-26, GUI routing:** generated forms and the raw runners route declared `long-running`
  and `external-handoff` commands through `StartCommand`, so the daemon's bounded `RunCommand`
  path cannot kill an install at 180 seconds. Minecraft launch/repair and pack import/export,
  plus Sunrise prepare/setup, now declare their execution shape.
- **2026-11-26, module refresh:** the Modules page waits for a streamed install/remove terminal
  event, reloads the list and trust audit, shows the result, and only then claims a restart.
  `module list` carries manifest diagnostics in its payload and the page renders them even when the
  audited module list is empty.
- **2026-11-26, core attach:** `rl attach OP --follow` streams the core daemon's progress frames on
  standard error in machine mode; the Tools page starts that command to follow a core operation.
  The shared `ModuleManifestReader` now owns manifest defaults, required fields and exception
  handling for startup, audit and local package management.
- **2026-11-26, form lifecycle:** the generated form closes before it starts a streamed command, so
  a controller notification cannot rebuild a route that is being popped. A widget test now submits a
  consented process command and checks the exact argv.
- **2026-11-26, preflight consent:** commands can declare a read-only `preflight` command id; the
  catalog carries it and generated forms require a successful preview before submitting a selected
  network/process/write/delete effect. Minecraft install/repair use `instance plan`; pack import
  uses `pack inspect`.
- **2026-11-27, one status page:** every game's `status` now renders through the core's fetch page
  (`FetchView`, `FetchProductResult`, `Re.Cli.FetchRenderer`): an emblem, boxed sections of
  meaning-labelled facts, the next command, and a palette. A module supplies facts and emphasis and
  never a renderer; Minecraft's game-local `StatusRenderer` is gone, and Sunrise and Terraria no
  longer print an undifferentiated field list. The page is dropped to plain text under `--no-color`,
  loses its emblem on a narrow terminal, and is never serialized, so `--json` is unchanged.
- **2026-11-27, fetch logos:** a status page may carry its own ASCII art (`FetchArt`: coloured
  text runs, no markup, no layout) and the renderer draws it at the fetch-tool scale, centred
  beside the boxes. Minecraft ships a creeper face, Terraria a world tree, Sunrise a rising sun;
  a game without art keeps the abbreviated block-letter emblem. Terraria's page also lost the
  rows that only restated an install state already in the app row, so its three boxes fit beside
  the logo.
- **2026-11-28, compact Terraria page:** the status page now keeps one line per fact. The Steam
  box shows `Root` (`~/.steam/steam (+1 library)`), `Client` (`stale (pid N)`), and `Account`
  (`name · ownership unverified`); the Terraria box shows `Game dir`, `Game`
  (`Terraria 26902183 · tModLoader 26394429`), `Bootstrap`, `Mods`, `Save`, `Target`, and
  `Workshop` (`readable (1281930)`). The old prose details (`Discovery`, `Ownership`, `Workshop
  hint`, bootstrap sentence) remain in the flat fields and `--json`; the page derives short
  values from the typed status instead of copying `Detail`. Home paths print as `~/...`, and the
  longest label dropped from `tModLoader bootstrap` to `Bootstrap`, so the value column starts
  eleven cells earlier and no row wraps at 100 columns (the two boxes are ~47 and ~58 cells, not
  the 92-cell cap).
- **2026-11-28, module-owned surface metadata:** a command now declares the typed payload it
  returns (`[Command(PayloadType = "…")]`), and the catalog carries it without a core switch; the
  old id map is gone, and the desktop catalog parses the name so a surface can choose a renderer
  locally. `module.json` gained `kind: game | extension`; a game module must contribute readiness
  or a launcher game, checked by conformance (`game.no-presence`) and by a loader diagnostic, so a
  commands-only game cannot disappear from the GUI silently. The scaffold stamps the kind, and the
  three first-party games declare it. Official and community modules use the same field; neither
  carries a core list entry.
- **2026-11-28, format-neutral images:** `ImageRef` carries an optional `ImageCrop` (a pixel
  rectangle), and `Pixels.From` samples it when it fits the image; an out-of-bounds crop falls back
  instead of showing a partial face, and avatars centre-crop when a producer gives no region. The
  Minecraft skin crop (`Skin.cs`, 8×8 at offset 8,8 in a 64×64 atlas) is deleted from the shared
  UiKit. A game that knows its own atlas supplies the crop; the CLI and any other surface stay
  format-neutral, and the procedural placeholder still fills a missing portrait.
- **2026-11-28, complete game sample:** `samples/Re.Sample.Game/` is a copyable in-tree game
  module with manifest `kind: game`, readiness, a payload-declaring command, a fetch status page,
  its own art and a `ModuleTestHost` suite. It is wired into the solution and the gate; adding a
  game still needs no core or gate edit.
- **2026-11-28, store-less game:** RimWorld joins as a GOG/direct install. `rl rimworld setup`
  persists explicit game/configuration directories, `RL_RIMWORLD_DIR`/`RL_RIMWORLD_CONFIG` remain
  deployment overrides, and Steam app `294100` is only a last discovery source. The ecosystem owns
  `ModsConfig.xml` preservation, atomic writes with timestamped backups and a running-game refusal,
  a dependency/load-after sorter with cycles and version diagnostics, profiles, and directory/zip
  import with zip-slip rejection. Status points at `mods sort --apply` while the active order
  differs, instead of claiming the game is ready.
- **2026-11-28, Thunderstore host:** Valheim joins with its own `Re.Eco.Valheim` Thunderstore
  client, a singleton BepInEx loader (a pinned old pack never downgrades an installed one), safe
  package extraction, dependency-closure installation, and BepInEx directory links per profile.
  A `default` profile exists on first run, so the first `mods install` is the whole setup, without
  r2modman's separate manager, profile ceremony or browser round trip. Status is read-only against
  the real Steam install; the module constructs without Steam or the game.

## Register

### A. Game and host model

#### NSG-01 - The game capability model is implicit

- **Status:** resolved in protocol v4. **Priority:** P0.
- **Evidence:** before this slice, `LauncherGameState` carried `TracksInstances`, selected account, selected instance,
  and an instance list. It has no way to say "accounts do not apply", "the store is Steam", or
  "launch is an external handoff". The desktop workspace always renders an Instances section and an
  Account section; Terraria showed both even though it consumes neither.
- **Why it hurts:** every non-Minecraft game either lies with an empty model or needs a new boolean
  special case. The next game will add DLC, editions, servers, or external stores and hit the same
  problem.
- **Direction:** add a platform-owned `GameCapabilities` value to the readiness/overview contract:
  `instances: none|managed|external`, `accounts: none|shared|external`,
  `install: managed|external`, `launch: managed|external`, `mods: none|local|workshop|managed`.
- **Done when:** the Terraria workspace hides Instances and Account by contract; Minecraft and
  Sunrise render exactly as they do today; the capability value appears in `--json overview`.

#### NSG-02 - External installation has no state model

- **Status:** resolved for Steam. **Priority:** P1.
- **Evidence:** before this slice, `TerrariaApp.Installed` was a boolean derived from a Steam manifest and a directory.
  Steam's install request is asynchronous. A game can be "not installed" while Steam is downloading
  it, and "installed" while a Steam update is pending. Readiness now maps `StateFlags` to the stable
  install vocabulary and carries structured `installEvidence`: the selected app, build id,
  last-updated time, and the safe source token `steam-appmanifest`. The GUI shows a build suffix,
  never a synthetic percentage.
- **Why it hurts:** the launcher cannot distinguish "install requested", "downloading", "needs
  update", "owned but not installed", and "not owned". Status and GUI text become guesses.
- **Direction:** define `ExternalInstallState` with evidence and timestamps:
  `unknown|not-installed|queued|installing|installed|update-pending|unavailable`, plus an optional
  `BuildId`, `LastUpdated`, and a human-readable source.
- **Done when:** Steam's `appmanifest` and `StateFlags` map to those states, and the GUI can say
  "Steam is installing" without a fake percentage.

#### NSG-03 - "Launch accepted" is not "game finished"

- **Status:** resolved for the Steam handoff. **Priority:** P1.
- **Evidence:** before this slice, `SteamCommandResult` meant Steam accepted `-applaunch`; the game is a child of Steam,
  not of `rl`. The product result calls this "accepted" and includes a caveat. Play now carries a
  typed `launchOutcome`: `external-handoff` when Steam accepted the request, `refused` when it did
  not. A refusal keeps the same typed payload instead of dropping it. The flat result says
  "handed to Steam; Steam owns the game process and its exit", never "complete" or an invented
  exit code. Terraria never produces `managed-exit` because Steam owns the process.
- **Why it hurts:** Activity and generic operation vocabulary are shaped around supervised process
  exit. A Steam game has no exit code, can be relaunched by Steam, and can outlive the launcher.
- **Direction:** make the launch result typed as `managed-exit | external-handoff | refused`, and
  have GUI labels say "handed to Steam" rather than "complete". Do not fabricate an exit code.
- **Done when:** no surface claims the game exited successfully when only the handoff was accepted.
- **Evidence tests:** `TerrariaGameTests` covers accepted, rejected and preview outcomes;
  `TerrariaLaunchOutcomeProductTests` goes through the product adapter; the Flutter
  `CommandResultCard` test asserts the handoff label and absence of an exit claim.

#### NSG-04 - Editions and targets are command-local

- **Status:** worked around. **Priority:** P2.
- **Evidence:** Terraria has vanilla and tModLoader; the module models them as a command enum and a
  `TerrariaApp` pair. There is no first-class target list for the workspace.
- **Why it hurts:** a game with DLC, expansions, modded clients, or separate server tools cannot
  expose a picker without inventing an instance list or a second module.
- **Direction:** consider a neutral `GameTarget` list (`id`, label, capabilities, installed, selected)
  separate from launcher-managed instances. Do not generalize until a second game needs it.
- **Done when:** a target picker is generated from module data and works for both editions without
  hardcoded UI.

#### NSG-05 - Account applicability leaks into external games

- **Status:** resolved. **Priority:** P1.
- **Evidence:** the Terraria workspace rendered "No bound account" and account chooser buttons. The
  module does not consume the account broker; Steam owns identity. The workspace account card is
  now gated by `usesAccounts`, and the home account prompt/card only appears when at least one
  installed module consumes accounts. A Terraria-only install shows its game card, not a dead-end.
- **Why it hurts:** users are invited to bind a credential that the game never reads. It also makes
  the launcher look confused about where identity lives.
- **Direction:** the capability model from NSG-01 supplies `accounts=none|steam|shared`. The GUI
  renders account controls only for `shared`; a Steam game may link to Steam's own account state.
- **Done when:** Terraria has no account chooser; Minecraft and Sunrise keep theirs.

#### NSG-06 - Readiness prerequisites that cannot be installed by the launcher are text-only

- **Status:** worked around. **Priority:** P2.
- **Evidence:** when Steam is absent, `TerrariaReadiness` returns a `Next` sentence ("Install Steam,
  then run: rl terraria status") and a step with no command. `ReadinessStep.Command` is nullable, so
  the GUI has no action to offer.
- **Why it hurts:** a newcomer reaches a dead end; the platform cannot install Steam or tell the
  difference between "missing prerequisite" and "broken game module".
- **Direction:** add a prerequisite kind/link field to readiness steps. The launcher still cannot
  install Steam, but the GUI can show the prerequisite and the exact verification command.
- **Done when:** "Steam missing" is a typed prerequisite, not a sentence hidden in `Next`.

### B. Module ecosystem

#### NSG-07 - There is no public module SDK

- **Status:** resolved for the contract boundary; package publication remains. **Priority:** P0.
- **Evidence:** `ILauncherModule`, `ModuleServices`, `ModuleOptions`, the contract stamp and
  `ModuleCommandGroup` now live in `Re.Module.Sdk` (contract version 3). `Re.Modules` contains only
  the loader, trust policy and deployment; it is not referenced by the external sample. The sample
  compiles against one `Re.Module.Sdk` project reference, loads through the real loader, and a test
  asserts the contract types are in the SDK assembly. Command/product/account contracts stay in the
  core contract assemblies and arrive transitively.
- **Why it hurts:** before version 2 an outside author compiled against app internals; an internal
  refactor could break their binary. The host could only load modules built from the same tree.
- **Remaining:** publish and test the actual NuGet package from an empty project, add an API
  compatibility baseline for future contract versions, and ship the project template.
- **Done when:** a sample module outside this repository builds against the published package and
  loads in a test host without referencing internal projects.

#### NSG-08 - "Signed" trust is a label, not a verification

- **Status:** resolved for the explicit trusted-extension boundary. **Priority:** P0.
- **Evidence:** signed manifests carry `sha256`, `signature` and `signatureAlgorithm`; the loader
  verifies the digest and ECDSA P-256/SHA-256 signature before `Register`, and a pinned deployment
  refuses unsigned packages. `LoadedModule.Verification` records the evidence. The raw
  `ISecretVault` and `SecretsFor` factory are no longer in `ModuleServices`; a plugin gets only its
  scoped activation-context vault. Manifest `settings` scopes `ModuleOptions.Configuration`, and
  module list/audit/install plus the Modules page carry an explicit trusted-code warning.
- **Why it hurts:** a third-party module still runs in-process with the launcher's permissions and
  can read the process environment or filesystem. Signatures are admission control, not isolation.
- **Direction:** keep the trusted-extension model explicit. A real sandbox needs a separate process
  and capability RPC; do not pretend the current signature or attenuation boundary provides it.
  This is deferred for the first product phase. If a Rust host replaces the core later, preserve the
  command catalog, typed payloads, daemon protocol and module manifest as the language-neutral seam.
- **Done when:** a tampered package is refused before `Register` runs (done), and the model is
  described as trusted code everywhere while accidental secret/setting sharing is attenuated
  (done).

#### NSG-09 - No module distribution, versioning, or rollback

- **Status:** resolved for local and separately shipped packages. **Priority:** P0.
- **Evidence:** `rl module list/verify/install/update/rollback/remove` accepts a directory or a
  `.zip`/`.tar`/`.tar.gz`/`.tgz` package, stages it, validates the whole set through the real loader
  and trust policy, moves it under the writable user root, retains three rollback points and records
  accepted digests in a local trust history. Bundled modules load first and cannot be shadowed.
  Revocation metadata can refuse an id/version/digest before load. The base release is game-free;
  game packages are separate artifacts. The signed `re.module-registry` document adds online
  discovery: `module registry list/verify/install` fetches it from the official URL, `RL_REGISTRY`
  or `--registry`, verifies the offering signature and whole-archive digest, and stages the selected
  package. Optional modules are never pulled in implicitly. Hot unload remains future work.
- **Why it hurts:** the official registry is a static signed document, so there is no search
  ranking, review system or automatic server-side update channel yet.
- **Direction:** keep the loader's staging + validation path as the single install gate; publish
  per-game entries from independent repositories; add a signed index only when a hosting endpoint
  and moderation policy exist.
- **Done when:** a module can be discovered, installed from a file or signed index, updated
  independently, and removed or rolled back without leaving the platform unusable.

#### NSG-10 - Shared assembly policy is a static host list

- **Status:** risk. **Priority:** P1.
- **Evidence:** `LauncherModuleLoader.SharedAssemblies` names the platform assemblies shared with
  module load contexts. `Re.Module.Sdk` is now on that list, so modules and the host agree on the
  contract types. `Re.Steam` and `Re.Eco.Terraria` are not on it: one Terraria module works, but two
  modules referencing `Re.Steam` would each load their own copy.
- **Why it hurts:** type identity, caching, and future cross-module services depend on this list;
  adding a shared platform library requires editing the host and no module can declare the need.
- **Direction:** distinguish stable platform contracts from game libraries. Add a host-owned
  mapping/version for contracts that must be shared. Do not let an untrusted module choose arbitrary
  shared assemblies.
- **Done when:** two Steam-backed modules either share one `Re.Steam` contract instance or can state
  that they intentionally do not interoperate.

#### NSG-11 - The manifest cannot describe capabilities or API compatibility

- **Status:** resolved for declarative capabilities and pre-load compatibility. **Priority:** P0.
- **Evidence:** `module.json` schema 2 supports `capabilities` alongside `schemaVersion`, `version`,
  `minHostApi`, `permissions` and trust fields. The shared reader rejects an unknown schema, a
  newer host API, an unknown field, a malformed/duplicate capability and capabilities without
  schema 2 before any assembly load. `module list` and `module audit` report declared
  capabilities without registering the module; `LoadedModule.Capabilities` preserves them after
  load. Capabilities remain descriptive, not grants or runtime truth; readiness/game contributions
  are still the runtime evidence.
- **Direction:** keep the declared set minimal and namespaced; do not use it to gate effects. Add a
  new manifest schema when a field is added or renamed, and keep the assembly contract separate.
- **Done when:** an incompatible manifest is rejected before assembly load with a named reason
  (done), and a surface can list module capabilities without registering the module (done).

#### NSG-12 - No module template or conformance harness

- **Status:** resolved. **Priority:** P0.
- **Evidence:** `rl module new` writes a loadable project, manifest, README and test project;
  `Re.Module.Testing` builds the real host and CLI runner over in-memory services; generated tests
  cover conformance, load, command listing, readiness and a command run. The gate creates the
  scaffold through the published CLI, tests and publishes it, then verifies it with `rl module
  verify`.
- **Why it hurts:** every new author rediscovers the same boilerplate and tests a different shape.
  Regressions in module loading or command declaration are not caught for third-party modules.
- **Done when:** a fresh module from the template passes conformance and appears in `rl commands`
  without editing the platform (done; `scripts/check-module-template.sh`).

### C. External store and Steam

#### NSG-13 - External stores were not a seam

- **Status:** worked around by adding a concrete library. **Priority:** P2.
- **Evidence:** `Re.Steam` is new and game-neutral, but it is the only store adapter. Nothing models
  "the game is owned by an external client" or "the launch is a handoff".
- **Why it hurts:** an Epic/GOG/standalone game repeats the discovery and launch work; the GUI cannot
  reason about external state uniformly.
- **Direction:** do not abstract for one adapter. First formalize the state and launch contract
  (NSG-02, NSG-03). Add an `IExternalGameClient` seam when a second store actually exists.
- **Done when:** the decision is recorded and a second store can be added without touching game
  modules' commands or the core.

#### NSG-14 - Steam discovery is Linux-first and only partially exercised

- **Status:** risk. **Priority:** P1.
- **Evidence:** roots cover `~/.steam`, `~/.local/share/Steam`, Flatpak, macOS, and an optional
  `ProgramFiles`. Tests use fake directories. Windows/macOS packaging is explicitly not exercised by
  the Linux gate; Snap and unusual library layouts are not covered.
- **Why it hurts:** a Windows player or a Flatpak-only setup may be told "Steam not found" even
  though Steam is installed.
- **Direction:** add platform fixtures for Windows/macOS path shapes, Flatpak, Snap, and multiple
  libraries; document the supported matrix; make status name the paths it inspected.
- **Done when:** unsupported-but-plausible layouts produce an actionable diagnostic, not a silent
  "not installed".

#### NSG-15 - No Steam client/session/ownership model

- **Status:** partially resolved. **Priority:** P1.
- **Status:** partially resolved. **Priority:** P1.
- **Evidence:** discovery reads manifests and reports client process presence from the pid file.
  It also reports the most recent remembered login from `config/loginusers.vdf` as local evidence.
  It still cannot answer "which user is active now", "does this account own the app", or "is this a
  family-share license"; the launch may be accepted and fail later inside Steam.
- **Why it hurts:** readiness can say "ready" while the client is closed, the account is wrong, or
  the license is unavailable. The launcher cannot offer a truthful next step.
- **Direction:** add a read-only Steam session probe using process presence and the client's own
  files; do not ask for credentials. Surface `client-running`, `owned`, `family-share`, and
  `launch-needed`.
- **Done when:** `rl terraria status` distinguishes "installed, Steam closed" from "installed,
  launching" and from "not owned".

#### NSG-16 - Install requests have no progress or completion event

- **Status:** risk/accepted. **Priority:** P1.
- **Evidence:** `steam://install/<id>` opens Steam's flow and returns. Status only sees the manifest
  and `StateFlags`; there is no byte progress, queue position, or completion callback.
- **Why it hurts:** the GUI can say "Steam accepted" but cannot show a useful installing state. The
  user may wait on Steam's UI with no launcher feedback.
- **Direction:** model external install state (NSG-02), poll boundedly, and show "Steam handles the
  download" rather than a fabricated progress bar. Optional: read Steam's own download log if it is
  stable enough.
- **Done when:** a fresh install has a truthful state transition and no launcher timeout.

#### NSG-17 - Workshop downloads are not subscriptions

- **Status:** risk. **Priority:** P1.
- **Evidence:** the module uses `steam +workshop_download_item 1281930 <id>`, then relies on
  tModLoader's patch that scans every directory under `workshop/content/1281930` rather than asking
  Steam for subscribed items. Downloaded items are not subscriptions, so Steam does not auto-update
  them.
- **Why it hurts:** future tModLoader versions could change the scan behavior; a mod may become
  stale without the user noticing.
- **Direction:** keep the current no-credential download, but treat it as an explicit product
  contract: document no auto-update, expose `mods update`/`--force`, and add a real-tModLoader smoke
  test that proves downloaded non-subscribed items load. Revisit subscriptions if Steam exposes a
  supported local API.
- **Done when:** a compatibility test fails loudly if tModLoader stops loading downloaded items.

#### NSG-18 - Download completion is a stability heuristic

- **Status:** resolved. **Priority:** P1.
- **Evidence:** `WaitForDownloadAsync` polls the Workshop item directory and waits for two stable
  `.tmod` fingerprints. Steam emits no completion event. The predicate now also requires a readable
  `TMOD` magic header and rejects any `.tmp`, `.part`, `.partial` or `.crdownload` file. A partial
  file that keeps a stable size is not eligible.
- **Why it hurts:** enabling a truncated `.tmod` produces a confusing tModLoader load failure rather
  than a download failure.
- **Direction:** add a stronger settled predicate: required metadata file, nonzero files, no
  temporary extensions, and ideally a tModLoader-readable header check. Keep a bounded timeout and
  report the last observed state.
- **Done when:** a partial-content fixture is never enabled and a retry can finish it.
- **Evidence tests:** `PartialDownloadIsNeverEnabled`; all existing valid-header install/list tests.

#### NSG-19 - Mod catalog is third-party and has no version compatibility filter

- **Status:** risk. **Priority:** P1.
- **Evidence:** name resolution and search use `https://tmlapis.le0n.dev/1.4`, a public mirror; the
  full list is about 32 MB. The module reads `mod_references` and internal names, but does not filter
  versions by the installed tModLoader build.
- **Why it hurts:** the catalog may be unavailable, stale, or return a mod version incompatible with
  the local tModLoader; the user then gets a load-time failure.
- **Direction:** introduce `IModCatalog` with a cached mirror implementation, expose staleness and
  source in results, and filter/warn by `tmodloader_version`. Keep installation by Workshop id
  working without the catalog.
- **Done when:** install by id succeeds offline, and an incompatible version produces a warning
  before enabling.

#### NSG-20 - enabled.json can be overwritten while tModLoader is running

- **Status:** resolved for the local write path. **Priority:** P1.
- **Evidence:** before this slice, tModLoader read and rewrote `enabled.json` at startup and on exit; The launcher
  writes it atomically, but does not detect a running tModLoader or coordinate with it.
- **Why it hurts:** enabling a mod while the game is open can be lost, and the user sees a different
  load set after restart.
- **Direction:** detect the tModLoader process or a lock file; refuse with an exact "close and
  restart" message, or write a pending set that the next launch applies. Do not silently overwrite.
- **Done when:** an automated test and a real smoke test cover "game running, install requested".

#### NSG-21 - tModLoader bootstrap is invisible to readiness

- **Status:** risk. **Priority:** P2.
- **Evidence:** on this machine tModLoader's first launch downloaded .NET 8 into its own directory
  before the game started. The Steam manifest was already installed, so the launcher considered the
  game ready.
- **Why it hurts:** a first launch can take minutes and fail without launcher diagnostics, even
  though readiness said "Ready to play".
- **Direction:** add an optional game-owned bootstrap readiness check and doctor probe that reads
  tModLoader's local logs/runtime directory; report it as a first-launch step, not as a fake game
  install.
- **Done when:** status distinguishes "installed" from "first-launch bootstrap pending".

#### NSG-22 - No update, repair, or uninstall surface for external apps

- **Status:** accepted, but incomplete. **Priority:** P2.
- **Evidence:** the module exposes status/install/play/mods. Steam owns uninstall, verify, and update.
- **Why it hurts:** a user looking for platform-consistent controls finds no way to verify files,
  update, or remove a game from the launcher.
- **Direction:** add thin external actions (`open Steam page`, `verify`, `uninstall` with consent) or
  explicitly document that Steam is the only management surface. Do not duplicate Steam file logic.
- **Done when:** every exposed action has truthful ownership and an explicit consent rule.

### D. Operations, commands, and GUI

#### NSG-23 - Foreground commands conflict with long external operations

- **Status:** partially resolved. **Priority:** P0.
- **Evidence:** before this slice, `relaunchd` had a global `COMMAND_TIMEOUT` of 180 seconds and `StartCommand` owns the
  child until exit. `TerrariaMods.WaitForDownloadAsync` alone allows three minutes; a large mod pack
  can exceed both. The daemon README says events are live-only and `StartCommand` does not attach to
  the CLI's durable operations.
- **Why it hurts:** a big mod install can be killed mid-download by the GUI path; closing the window
  loses the operation; there is no replay or attach. This is the most likely failure after the demo
  succeeds.
- **Direction:** route game installs and mod downloads through durable daemon operation kinds, with
  attach/replay and a game-owned timeout. Keep `StartCommand` for short diagnostics only. Command
  declarations should be able to say `execution: foreground|background`.
- **Done when:** a ten-minute fake download survives a GUI restart, can be attached, and reports a
  terminal state.
- **Resolution:** command execution metadata now routes the GUI's long and external commands through
  `StartCommand`, leaving `RunCommand` bounded for reads. `relaunchd` owns the child and retains its
  event history, so closing the window no longer kills the work; core-daemon operations gained an
  `attach --follow` path and a Tools action. A game-owned timeout is still outside this surface.

#### NSG-24 - Cancellation does not model an external queue

- **Status:** open. **Priority:** P1.
- **Evidence:** canceling the `rl` process stops the launcher's wait, but Steam may continue
  downloading the queued Workshop item. `enabled.json` is only written after the wait succeeds.
- **Why it hurts:** the user sees "cancelled" while bytes keep moving, and a retry has to reason
  about partially downloaded Steam state.
- **Direction:** model `local-wait-cancelled` separately from `steam-cancelled`; make retry
  idempotent and inspect the content folder before re-requesting.
- **Done when:** cancel followed by retry converges without duplicate downloads or a corrupt enable
  list.

#### NSG-25 - Consent flags are generic booleans

- **Status:** partially resolved. **Priority:** P1.
- **Evidence:** before this slice, the Terraria mod form showed `--allow-sources`, `--allow-launch`,
  and `--force` as ordinary switches. The user can enable one and get a failure; the GUI does not know which flag
  reaches the network, starts a process, or changes state.
- **Why it hurts:** consent is the platform's safety contract, but the catalog exposes only names
  and help text. A future destructive flag can be rendered like a harmless toggle.
- **Direction:** add structured parameter metadata: effect (`network`, `process`, `write`,
  `delete`), source reach, default, and whether a flag is required by another flag. The generated
  form groups effects and shows exact consequences.
- **Done when:** a form cannot submit an install without explaining both the network and process
  effects, and the CLI error names the same missing consent.
- **Progress:** parameter effects are structured and shown, and a consent-bearing command may declare
  a read-only `preflight`; the generated form requires its successful result before submission and
  shows the plan evidence. Source reach/default/flag-dependency metadata is still not modeled.

#### NSG-26 - Product command boilerplate is high

- **Status:** worked around. **Priority:** P2.
- **Evidence:** eight Terraria commands required command records, input records, a plugin export, a
  registration method, and a large adapter switch. Minecraft has multiple adapters and command
  files with the same shape.
- **Why it hurts:** a third-party game author must learn several layers before the first command;
  drift between input records and adapter switches is easy.
- **Direction:** keep the ProductCommand seam, but add a source generator or a higher-level
  command-builder that derives the adapter from declared operations. Do not hide consent or error
  semantics.
- **Done when:** adding a simple command is one declaration plus one handler method.

#### NSG-27 - Typed payloads are optional and game modules may stop at flat fields

- **Status:** accepted, with a gap. **Priority:** P2.
- **Evidence:** Terraria returns `ResultField` values and rich terminal panels, but no typed
  `Launcher...View` payload. The GUI result card works because it reads flat fields, but a richer
  mod/edition UI would parse labels.
- **Why it hurts:** the platform's own typed payload convention is not enforced; each game decides
  whether GUI gets a stable shape.
- **Direction:** define a minimal payload expectation for new modules (status, list, result), or add
  a conformance warning when only labels are available. Keep payload versioning per game.
- **Done when:** the GUI can render Terraria mod/edition state without label parsing in a future
  richer screen.

#### NSG-28 - The form vocabulary is too narrow for non-standard games

- **Status:** open. **Priority:** P2.
- **Evidence:** the generated form supports text, number, boolean, and enum. There is no directory or
  file picker, no multi-select, no secret field, and no dynamic "required if" relationship.
- **Why it hurts:** world selection, player profiles, modpack files, and server addresses become
  raw paths typed by hand; mistakes are discovered only at runtime.
- **Direction:** extend `LauncherCommandParamView` with control kind, suggestions, and validation;
  keep the generic primitive types underneath. Ship path suggestions from module-owned completion
  sources.
- **Done when:** a world file can be selected from a generated form without game-specific Dart.

#### NSG-29 - The GUI renders by presence, not by capability

- **Status:** resolved in protocol v4. **Priority:** P1.
- **Evidence:** before this slice, the Terraria workspace showed an empty Instances card with "readiness only" and an
  Account card with no binding. The capability data needed to suppress them does not exist.
- **Why it hurts:** a new game looks unfinished even when its commands are complete.
- **Direction:** make the workspace sections capability-driven (NSG-01); use "Steam-managed" or
  "No launcher instances" only when the game explicitly says so. Do not key layout off non-empty
  lists.
- **Done when:** a readiness-only Steam game shows readiness and commands but no fake instance or
  account affordances.

#### NSG-30 - Execution lifecycle is not visible in the command catalog

- **Status:** resolved. **Priority:** P1.
- **Evidence:** the catalog describes parameters but not whether a command is a read, a preview, a
  long-running operation, a destructive action, or an external handoff. The GUI treats every
  submitted command as a foreground command.
- **Why it hurts:** the UI cannot choose between a result card, an operation dock, or a handoff
  message without a game-specific rule.
- **Direction:** add a declaration-level `Effect`/`Execution` descriptor and let the generic daemon
  choose the transport. This overlaps with NSG-23 and NSG-25 but belongs in the command contract.
- **Done when:** a long install uses the operation dock automatically and a read does not.
- **Resolution:** `CommandExecution` travels through the declaration and catalog; generated forms
  hide the bounded Run action for `long-running`/`external-handoff`, the raw runners resolve the
  same catalog, and the GUI starts those commands as streamed operations. Commands that must stay
  synchronous remain explicit `standard`/`read-only`.

### E. Security, testing, operations, and docs

#### NSG-31 - Real external integration is outside the gate

- **Status:** partially resolved. **Priority:** P1.
- **Evidence:** before this slice, unit tests covered VDF parsing, discovery, command arguments, mod closure, and fake
  Steam runs. The gate cannot launch the real Steam client or download a real Workshop item. The
  full integration was verified manually on this machine.
- **Why it hurts:** a Steam client change or a tModLoader layout change can break users while the
  gate stays green.
- **Direction:** add a fake Steam executable/fixture that writes `libraryfolders.vdf`,
  `appmanifest`, Workshop content, captures argv, and supports install/launch scenarios end to end.
  Keep a separate opt-in real-client smoke test outside the gate.
- **Done when:** the gate runs a complete fake Steam journey and the opt-in smoke test is documented.

#### NSG-32 - Generated-form widget coverage is weak

- **Status:** resolved. **Priority:** P1.
- **Evidence:** the form widget test that submitted `Run with live log` hit a framework
  `!_dirty` assertion during route pop. The test was removed; argv construction is covered by a
  catalog unit test, and the real GUI was verified manually. The form now starts a streamed command
  only after the sheet closes, which is the correct behavior but needs a stable widget test.
- **Why it hurts:** form behavior is the main GUI integration seam for every non-standard game. A
  manual-only test will not catch regressions in flags, enum selection, or consent ordering.
- **Direction:** add a widget test with a fake controller that records argv and never rebuilds the
  shell during pop; test default values, enum options, required fields, and consent flags.
- **Done when:** the generated form test runs deterministically in the gate.
- **Resolution:** the form now closes before it marks itself busy or starts the stream, and a widget
  test submits a consented process command and asserts the exact argv. The assertion that previously
  hit the Flutter `!_dirty` race is covered by the fixed ordering.

#### NSG-33 - No doctor probe or diagnostics for Steam/tModLoader

- **Status:** open. **Priority:** P2.
- **Evidence:** status returns a flat field list; failures are exception messages. There is no
  `TerrariaDoctorProbe` checking Steam root readability, manifest permissions, save-directory
  writability, enabled.json validity, or tModLoader logs.
- **Why it hurts:** "the launcher core refused the command" is the only diagnostic when a path,
  permission, or malformed JSON is the real cause.
- **Direction:** add a module-owned doctor probe with stable check ids and remediation text; surface
  Steam paths inspected and tModLoader log locations. Do not read credentials.
- **Done when:** `rl doctor` names a missing/unreadable Steam root and a bad enabled.json before a
  launch is attempted.

#### NSG-34 - Content validation boundaries are only partly explicit

- **Status:** risk. **Priority:** P2.
- **Evidence:** Steam manifest install paths are checked against the library root. Mod names from
  `.tmod` filenames and catalog metadata are written to `enabled.json` without a separate name
  grammar. Downloads are trusted to Steam and tModLoader for integrity.
- **Why it hurts:** a malformed catalog response or a hostile item folder can create confusing state
  even if it cannot escape the save directory.
- **Direction:** document the trust chain; validate names, sizes, and required metadata; reject
  duplicate/ambiguous mod identities; never use a mod-provided name as a path.
- **Done when:** malformed fixtures are rejected with a typed diagnostic.

#### NSG-35 - Documentation is first-party-oriented

- **Status:** resolved. **Priority:** P1.
- **Evidence:** `docs/game-module.md` explains how to add a game in this repository. It does not
  cover public SDK use, module packaging/trust, capabilities, external stores, or conformance. The
  Terraria-specific boundary lives in `docs/terraria.md`.
- **Why it hurts:** the prose is good enough for a core contributor but not for the external author
  the architecture wants.
- **Direction:** split into "in-tree game module", "third-party module author", and "external store
  adapter" guides, each with a working sample and a test harness. Link this register from the
  existing guide.
- **Done when:** a fresh author can go from empty directory to loaded module using only the docs and
  the template.
- **Resolution:** `docs/game-module.md` is the in-tree guide, `docs/module-sdk.md` covers the public
  package, manifest, signing, conformance and local distribution, and
  `samples/Re.Sample.ExternalModule/` is the working one-reference template. The external-store
  guidance is the register itself (NSG-01..NSG-06); there is no second store yet to justify a
  separate adapter interface.

#### NSG-36 - Shared-platform packaging is implicit and duplicated

- **Status:** low risk. **Priority:** P2.
- **Evidence:** every module publish carries copies of platform assemblies; the loader shares a
  hardcoded list by name. The desktop package bundles all module outputs. There is no declared
  assembly provenance or size/version check.
- **Why it hurts:** module size grows, version skew is hard to see, and the shared list can drift
  from what modules actually reference.
- **Direction:** add a package manifest of shared contract versions and a publish check that reports
  duplicated non-shared assemblies. Do not share game implementation libraries by default.
- **Done when:** a module publish fails if it carries a mismatched platform contract.

#### NSG-37 - The command catalog names typed payloads in a core switch

- **Status:** resolved. **Priority:** P1.
- **Evidence:** `src/Re.Cli.App/CommandCatalogPlugin.cs` maps `minecraft.*` and `terraria.*`
  command ids to payload type names in `PayloadType`, so a new game's typed result needs an edit in
  the core catalog. The desktop catalog (`apps/desktop/lib/src/state/command_catalog.dart`) does
  not read `payloadType` at all, so the field is advertised to machine surfaces but unused.
- **Why it hurts:** the "a new game edits no core" invariant breaks at the catalog, and the
  central list can name a type no consumer renders.
- **Direction:** declare the payload type on the command itself (attribute or declaration field)
  and thread it into `LauncherCommandView`; delete the switch. Add a conformance check that a
  command returning a typed payload names it.
- **Done when:** deleting the switch leaves every installed module's catalog unchanged.
- **Resolution:** `[Command(PayloadType = "…")]` now feeds `CommandDeclaration.PayloadType` and
  `LauncherCommandView.PayloadType`; the core switch is deleted and every formerly mapped command
  declares its own name. Modules own the value, so a community game needs no catalog edit. The
  desktop `CatalogCommand` now parses and exposes `payloadType` for a local renderer choice. The
  switch also carried a typo (`re.daemon.daemon.status` with a dot) that had silently dropped the
  daemon status payload; declaration fixes it. No conformance check was added: a payload name is a
  rendering hint, not a shape the core can verify.

#### NSG-38 - Avatar rendering is hardcoded to Minecraft skins

- **Status:** resolved. **Priority:** P2.
- **Evidence:** `src/Re.Cli.UiKit/Skin.cs` crops the 8×8 face at (8,8) of a 64×64 skin, and
  `RichRenderer` uses it for every avatar image. There is no generic avatar shape, region or
  module-supplied transform.
- **Why it hurts:** a second game with avatars either renders a full image where a head belongs or
  needs a shared UiKit edit, which the module boundary forbids.
- **Direction:** let an image card declare its avatar region and scale (or accept a module-owned
  transform); keep the Minecraft crop as one implementation of that contract.
- **Done when:** a non-Minecraft module shows a head/avatar without editing `Re.Cli.UiKit`.
- **Resolution:** the vocabulary carries a neutral `ImageRef.Crop` (`ImageCrop`: x, y, width,
  height in image pixels). `Pixels.From` samples the region only when it fits the image; an
  out-of-bounds or empty crop degrades to the placeholder. Avatars centre-crop when no region is
  given, and `Skin.cs` is deleted. A game that knows its atlas sets `Crop` on the `ImageRef` it
  produces; the surface never learns a game's skin layout. Existing fallback avatars keep their
  procedural placeholders.

#### NSG-39 - GUI discovery is not enforced by conformance

- **Status:** resolved. **Priority:** P2.
- **Evidence:** `OverviewProductPlugin` builds `games` only from `AddLauncherGame` snapshots and
  `IEcosystemReadiness` reports; `ModuleConformance` checks id uniqueness and never requires
  either. A module with commands only loads, routes, and passes conformance but never appears on
  the home page.
- **Why it hurts:** a hand-written game module can look complete in the CLI and be invisible in
  the GUI, with no diagnostic.
- **Direction:** declare the module kind in `module.json` (`"kind": "game"` or a `game`
  capability); conformance requires readiness or a launcher game for that kind, or warns with a
  stable code. The scaffold already emits readiness, so only hand-written modules can hit this.
- **Done when:** a game module without readiness or a launcher-game snapshot fails (or warns)
  during conformance instead of silently disappearing from the GUI.
- **Resolution:** `module.json` schema 2 accepts `"kind": "game" | "extension"`, with an unknown
  token refused before assembly load. `ModuleConformance.Inspect(module, kind: ModuleKind.Game)`
  reports `game.no-presence`, and the loader adds a startup diagnostic for the same condition while
  still loading the module, so the CLI stays usable. The `rl module new` scaffold stamps
  `"kind": "game"` and passes the kind in its conformance test; Minecraft, Sunrise and Terraria
  declare it. Official and community modules go through the same field.

#### NSG-40 - A game without a store is not a first-class install

- **Status:** resolved. **Priority:** P1.
- **Evidence:** Terraria and Valheim are discoverable only through Steam; a game that a person
  owns on GOG or unpacks by hand has no setup path, and the platform's install language assumed a
  store manifest.
- **Why it hurts:** a player who owns the game outside Steam cannot use the launcher at all, and a
  module author is pushed into inventing a second, game-specific settings surface.
- **Direction:** let a game module persist explicit game/configuration roots, keep deployment
  variables as read-only overrides, and use a store only as one discovery source. Status must
  succeed with no store and name the setup command.
- **Done when:** a game with no store manifest is listed, configured, modded and launched through
  the same commands and status page as a store-backed game.
- **Resolution:** `rl rimworld setup --game-dir/--config-dir/--clear` persists explicit roots in
  `<ProductPaths.Data>/rimworld/settings.json`; `RL_RIMWORLD_DIR`/`RL_RIMWORLD_CONFIG` remain
  deployment overrides, known GOG/direct paths are searched, and Steam app `294100` is the last
  source. Readiness and status work with no Steam; launch is the native executable, with Steam only
  as a fallback for a Steam install.

#### NSG-41 - Mod-manager safety is re-implemented per ecosystem

- **Status:** partially resolved. **Priority:** P2.
- **Evidence:** RimWorld writes an XML active list with atomic replacement, backups and a
  running-game check; Valheim writes profile JSON, SHA-256 file ownership and directory links, and
  refuses writes while the game runs. Both are correct, but the platform offers no shared
  contract for "a game-owned mod file I may rewrite" or "a profile I may switch".
- **Why it hurts:** each new moddable game repeats the same safety review and can get one detail
  wrong (backup, unchanged-hash deletion, symlink escaping, running-process race).
- **Direction:** keep the write shapes game-owned, but factor the invariants into a small neutral
  helper or checklist (atomic replace, timestamped backup, unchanged-hash deletion, link/real-path
  separation, running-game refusal) before a third game repeats them. Do not invent a universal
  mod format.
- **Done when:** two ecosystems share the safety primitives and their tests, without sharing game
  metadata or load-order rules.
- **Resolution so far:** RimWorld's `RimWorldModsConfigFile` and installer, and Valheim's
  `BepInExLoader`, `ValheimProfiles` and `SafeZip`, implement and test those invariants locally.
  The shared helper is deliberately deferred until a third moddable game proves the same shape.

#### NSG-42 - Third-party mod hosts need a game-owned client

- **Status:** resolved for Thunderstore/Valheim. **Priority:** P2.
- **Evidence:** Thunderstore is not a generic store like Steam; package metadata, dependency
  strings, zip layout and the BepInEx loader are specific to the Valheim community. Putting a
  Thunderstore client in the core would add a second store by accident.
- **Why it hurts:** a naive shared client hardcodes one community's API and loader, or leaks
  package names into the core.
- **Direction:** keep the HTTP client, package-spec parser and archive mapping inside the game's
  ecosystem; the module owns commands and consent. Share only generic HTTP/zip safety helpers.
  Treat a pinned loader dependency as a minimum, never as a downgrade of an installed singleton.
- **Done when:** a Valheim package install resolves dependencies, installs the loader on demand,
  rejects unsafe archives and never names Thunderstore in the core or GUI.
- **Resolution:** `Re.Eco.Valheim` owns `ThunderstoreClient`, `ThunderstorePackageSpec`,
  `SafeZip`, the singleton `BepInExLoader` and profile links. The module declares its commands and
  payloads; the core, CLI app and Dart GUI contain no Thunderstore or Valheim names. Tests inject
  HTTP and zip fixtures, and the live client was probed against the public API.

## Priority map

| Priority | Items | Meaning |
|---|---|---|
| P0 | NSG-01, NSG-07, NSG-09, NSG-11, NSG-23 | Required before claiming a third-party ecosystem or shipping long installs. |
| P1 | NSG-02, NSG-03, NSG-05, NSG-10, NSG-14, NSG-15, NSG-16, NSG-17, NSG-18, NSG-19, NSG-20, NSG-25, NSG-29, NSG-30, NSG-31, NSG-32, NSG-35, NSG-37, NSG-40 | Required for a truthful non-standard game UX and a trustworthy integration test. |
| P2 | NSG-04, NSG-06, NSG-13, NSG-21, NSG-22, NSG-24, NSG-26, NSG-27, NSG-28, NSG-33, NSG-34, NSG-36, NSG-38, NSG-39, NSG-41, NSG-42 | Product completeness, diagnostics, and lower-risk generalization. |

## Recommended implementation order

### Phase 1 - Truthful game shape

1. Add `GameCapabilities` to the readiness/overview contract.
2. Render GUI sections from capabilities; remove the Terraria account/instance mismatch.
3. Add `ExternalInstallState` and typed launch handoff results.
4. Add a module-owned doctor probe and a fake-Steam gate fixture.

Acceptance: a fresh Terraria install, an already-installed Terraria, and a missing-Steam machine
produce three distinct, truthful states without game-specific Dart.

### Phase 2 - Durable external operations

1. Add command execution metadata (`read`, `preview`, `long-running`, `external-handoff`).
2. Route external installs and mod downloads through daemon operations with attach/replay.
3. Remove the 180-second global assumption from that path or make the limit operation-owned.
4. Model cancellation as local wait + external queue, with idempotent retry.

Acceptance: a ten-minute fake Workshop download survives a GUI restart and can be attached to;
cancellation does not claim Steam stopped.

### Phase 3 - Public module SDK

1. Extract `Re.Module.Sdk` from stable contracts only.
2. Version the manifest schema and add capabilities/permissions.
3. Add the template and conformance harness.
4. Add a sample external module built against the package.

Acceptance: sample module loads with no reference to `Re.Cli.App`, `Re.Host`, or
`Re.Platform.Local` implementation assemblies.

### Phase 4 - Trust and distribution

1. Sign module packages and verify before `Register`.
2. Add install/update/rollback and a local trust store.
3. Define the permission model and make environment access explicit.
4. Quarantine incompatible or tampered modules without taking the platform down.

Acceptance: tampered package rejected; unrelated secrets unreadable by a game module; module update
does not require rebuilding `rl`.

### Phase 5 - External-platform hardening

1. Formalize the external-store seam only after a second store exists.
2. Add Windows/macOS/Flatpak/Snap fixtures and a real-client opt-in smoke test.
3. Add explicit update/repair/uninstall semantics where Steam owns the operation.
4. Consider target/edition models only when a second game needs them.

Acceptance: adding a second external store changes no core module or GUI page; unsupported paths
produce actionable diagnostics.

## Decisions still open

- **Single repo or ecosystem?** Is the supported distribution model still "all game modules ship
  with the launcher", or is independent module distribution a real goal?
- **Trust model:** signed trusted code with visible permissions, or a sandboxed process/RPC model?
  The current "Signed" label is not a security boundary.
- **Steam-only mod updates:** is "not subscribed, no auto-update" acceptable long term, or does the
  product need a subscription flow with its own credential/consent cost?
- **tModLoader data ownership:** one global tModLoader profile, or launcher-managed per-game profiles
  with `enabled.json` snapshots? Terraria currently uses tModLoader's global save directory.
- **External store abstraction:** one Steam adapter does not justify a generic interface yet; the
  state/launch contract is the part that must be generic now.
- **Command UX:** should the generated form hide advanced flags behind an "effects" disclosure, or
  keep every flag visible with structured warnings?

## Game-specific follow-ups, not platform blockers

- List and manage Terraria worlds and players.
- Import/export tModLoader mod packs.
- Launch a tModLoader server and manage server config.
- Surface tModLoader's own logs and crash diagnostics in the launcher.
- Add a Steam Workshop page link and a user-facing update hint.
- Add target-specific readiness for vanilla versus tModLoader.

These are legitimate product work, but they do not explain why a non-standard game does or does not
fit the platform. The register above is the platform work; this list is the game's own next layer.

## Preserve these invariants

- No core or GUI edits for a new game's commands, readiness, or workspace.
- One module owns its command root, ecosystem, readiness, instances/targets, and daemon operations.
- `rl commands` remains the single declaration source for the GUI.
- Readiness reads only local durable state; it never fetches metadata or bytes.
- Network and process effects are explicit and consented; prompts are visible events, never a
  silent default.
- A game with no launcher-managed instances says so explicitly; it never invents fake instances.
- Steam/GOG/other client content is read in place; the launcher does not become a second game
  installer.
- `gate.sh` discovers modules from manifests and does not name games.
