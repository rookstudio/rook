# Full-marathon backlog

This is the durable inventory for taking ReLauncher from its current Linux-first, early-GUI
state to a complete, independently extensible multi-game launcher. It is intentionally broader
than `known-gaps.md` and `nonstandard-game-integration.md`: those documents explain individual
decisions; this one says what is still missing, in dependency order, and what evidence closes it.

Update this file when an item ships or a decision changes. Do not mark an item done from a
declaration alone: the evidence column must name a test, command, artifact or real-client check.

## Baseline (verified 2026-11-27)

| Fact | Evidence |
|---|---|
| App HEAD | `b40eea6` on `fix/autonomous-hardening` |
| Core HEAD | `98e914f` on `master`; both trees clean |
| App gate | `./gate.sh`: 1252 passed, 0 skipped, publish + smoke + template + package lifecycle + desktop check |
| Core gate | 17 passed |
| Daemon | 24 cargo tests passed |
| Desktop | Flutter analyze clean; 19 tests passed; versioned Linux bundle + desktop install check |
| SDK | `Re.Module.Sdk 2.0.0` package-only consumer with `[Command]` and `ProductCommandResult` builds from the local feed |
| Installed CLI | `rl 0.0.0-preview.0.36`; six modules; stripped platform copies, prompt transport, signed-index/revocation tests, update/rollback, enumeration and overview verified |
| Packaging | Linux x64 tarball + desktop; Windows/macOS runners exist but are unexercised |
| Remote | no git remote configured; no push or release tag |

These are baseline facts, not a claim that every product path is complete.

## Definition of done

The marathon is complete only when all of the following are true:

1. Every `P0` and `P1` item below is shipped with its named evidence, or is explicitly accepted in
   the product docs with a tested refusal path.
2. The app gate, core gate, daemon tests, Flutter analyze/tests, SDK package consumer, and native
   release packaging gates are green from a clean checkout.
3. A real install/launch journey exists for each shipped game, with a fake hermetic journey in the
   gate and an opt-in real-client journey documented outside it.
4. Module authoring is possible from the published SDK without internal project references, with a
   template, conformance harness, version compatibility policy and upgrade/rollback story.
5. Windows, macOS and Linux release artifacts have been built and started on their native runners;
   signing/notarization limits are explicit.
6. The GUI can do everything the CLI can within the product surface, including prompts, consent
   evidence, durable operations, module management and diagnostics.
7. No production-dead subsystem, duplicate parser or compatibility seam remains undocumented, and
   every intended low-level command has an owner and a retirement rule.
8. Documentation describes only tested behavior; unresolved platform risks are marked as risks, not
   implied guarantees.
9. A remote exists and the final gate has been pushed, tagged and reproduced by CI.

Visual redesign is deliberately outside this marathon; the current shell only needs to remain
usable and module-neutral while the product seams are completed.

## Priority and effort

- **P0** blocks a safe third-party ecosystem or a release.
- **P1** blocks truthful non-standard-game UX, reliable long operations, or user trust.
- **P2** is product completeness, diagnostics, lower-risk generalization or speed.
- **S** under a day, **M** a few days, **L** a week or more, **XL** a multi-week subsystem.
- **Blocked** means an external dependency, not "nobody wrote it yet".

## Phase 1 - Truthful external-game UX

### GAME-01 - External install state with evidence

- **Priority:** P1. **Effort:** M. **Status:** resolved for Steam.
- **Current:** Steam `StateFlags` map to stable install tokens; `installState`, `installDetail` and
  optional `installEvidence` (`source`, `buildId`, `updatedAt`) are in the overview and protocol.
  The source is a safe token, not a machine path. The GUI shows a build suffix and no invented
  percentage.
- **Remaining for other stores:** reuse the evidence shape; a store that has no build/time must
  omit it rather than fabricating one.
- **Evidence:** readiness, overview JSON, daemon mapping, generated Dart and the workspace build
  suffix are covered by tests.

### GAME-02 - Typed external launch result

- **Priority:** P1. **Effort:** S. **Status:** resolved for Steam.
- **Current:** Steam Play returns a typed `launchOutcome` (`external-handoff` or `refused`), keeps
  the payload on refusal, and renders "handed to Steam; Steam owns the game process and its exit".
  Terraria never produces `managed-exit`; there is no synthetic exit code. A preview carries no
  outcome.
- **Evidence:** `TerrariaGameTests` covers accepted, rejected and preview states;
  `TerrariaLaunchOutcomeProductTests` goes through the product adapter; the Flutter
  `CommandResultCard` test asserts the handoff label and absence of an exit claim.
- **Remaining for other stores:** reuse the same vocabulary when a second external store is added;
  do not add a game-specific UI branch.

### GAME-03 - Readiness prerequisites as typed data

- **Priority:** P2. **Effort:** S. **Status:** worked around.
- **Current:** "Install Steam, then run..." is a sentence in `Next`; the step has no action.
- **Work:** add a neutral prerequisite kind and optional URL/verification command to readiness
  steps; render "Steam missing" as a prerequisite, not a hidden sentence.
- **Evidence:** fake missing-Steam readiness and the real status both distinguish missing
  prerequisite from broken game installation.

### GAME-04 - Editions/targets without fake instances

- **Priority:** P2. **Effort:** M. **Status:** worked around.
- **Current:** Terraria vanilla/tModLoader is a command enum; no first-class target picker.
- **Work:** add a neutral `GameTarget` list only when a second game needs it; keep it separate from
  launcher-managed instances and bind it to module capabilities.
- **Evidence:** a generated target picker selects vanilla/tModLoader and the generated forms use the
  chosen target without Dart edits.

### GAME-05 - Account applicability is fully capability-driven

- **Priority:** P1. **Effort:** S. **Status:** resolved.
- **Current:** protocol v4 hides instance/account sections per module capabilities. Home now shows
  the account prompt/card only when at least one installed module declares `usesAccounts`; a
  Terraria-only install shows the featured game instead of a dead-end account prompt.
- **Evidence:** the account-capable home test still opens accounts; the Terraria-only test asserts
  no `Create a player first`, no `Open accounts` and no `No bound account`; the workspace test still
  checks that Terraria has no account picker.

### GAME-06 - Steam platforms and discovery diagnostics

- **Priority:** P1. **Effort:** M. **Status:** resolved for local fixtures.
- **Current:** discovery covers Linux home, XDG, Snap, Flatpak, macOS Application Support and
  ProgramFiles; `SteamDiscoveryReport` names every searched root and the chosen root even when Steam
  is absent. Malformed app manifests are retained as typed issues instead of disappearing.
- **Remaining:** real Windows/macOS discovery needs native runners (REL-01/02). Snap/Flatpak shapes
  are fixture-tested, not exercised against a live client.
- **Evidence:** `SteamDiscoveryTests` covers Snap, missing-root diagnostics, chosen root and
  malformed manifest issues; `TerrariaGameTests` carries the report into status.

### GAME-07 - Steam session and ownership truth

- **Priority:** P1. **Effort:** M. **Status:** accepted for local evidence.
- **Current:** ownership is explicitly unknown; client running/stale/missing is probed. Status
  reports the most recent remembered login from local `loginusers.vdf` as evidence, not as the
  active session or ownership. An installed/Steam-closed launch is handed to Steam; a refusal stays
  authoritative and is never converted into an exit code.
- **Remaining:** wrong-account and likely-not-owned cannot be proven from local files without
  credentials or the Steam Web API. Proving them would require a credential the launcher
  deliberately does not store.
- **Evidence:** `SteamClientStateTests`, `SteamSessionProbeTests`, `SteamOwnershipState` and
  `TerrariaGameTests` cover selection, missing/malformed files, handoff and refusal.

### GAME-08 - External app update/verify/uninstall ownership

- **Priority:** P2. **Effort:** M. **Status:** accepted explicitly.
- **Current:** Steam owns update, verify and uninstall; the module exposes install/status/play/mods
  only. `docs/terraria.md` states that Steam is the only surface for those operations, and no
  command claims the launcher validated files.
- **Evidence:** the command catalog has no update/verify/uninstall action for Terraria;
  documentation names Steam as owner. Revisit only when a second external store needs the same
  seam (MOD-07).

## Phase 2 - Terraria/tModLoader depth

### TER-01 - tModLoader bootstrap and first-launch readiness

- **Priority:** P2. **Effort:** M. **Status:** resolved for local evidence.
- **Current:** `TerrariaBootstrapState` distinguishes pending from completed from tModLoader's
  private `dotnet` directory and launch log. Pending reports that the first Play will bootstrap and
  does not claim `TModLoaderPlayable`; launch is still handed to Steam. A second tModLoader launch is
  refused while its process is visible.
- **Remaining:** a real first-launch smoke needs a fresh tModLoader install and display; it is not
  claimed by the hermetic gate.
- **Evidence:** `TerrariaGameTests` covers pending → ready, readiness text and the double-launch
  refusal; `TerrariaDoctorProbeTests` covers the bootstrap finding.

### TER-02 - Workshop subscription and update contract

- **Priority:** P1. **Effort:** M. **Status:** resolved for the local contract.
- **Current:** direct `workshop_download_item` remains deliberately non-subscribing; Steam does not
  auto-update those items. `rl terraria mods update --allow-sources --allow-launch` re-downloads
  every installed Workshop item and re-enables only settled content. User docs state the policy.
- **Remaining:** proof that a real tModLoader build scans a non-subscribed download is a real-client
  smoke, not a hermetic claim.
- **Evidence:** `TerrariaModsTests.UpdateRefreshesAnAlreadyDownloadedWorkshopItem` and the settled
  header/transient checks; `docs/terraria.md` documents no auto-update.

### TER-03 - Settled-download predicate

- **Priority:** P1. **Effort:** S. **Status:** resolved.
- **Current:** a Workshop item is settled only when at least one `.tmod` has the `TMOD` magic, the
  fingerprint is stable for two polls, and no `.tmp`/`.part`/`.partial`/`.crdownload` file is
  present. Invalid archives are not listed or enabled. The timeout remains bounded and names the
  item.
- **Evidence:** `PartialDownloadIsNeverEnabled` writes a stable non-TMOD file and asserts a timeout
  with no `enabled.json`; valid-header fixtures still install and list.

### TER-04 - Mod catalog compatibility and offline behavior

- **Priority:** P1. **Effort:** M. **Status:** resolved for cached metadata.
- **Current:** catalog results carry source (`network`/`cache`/`none`), cache timestamp, stale
  fallback warning and concurrency-safe refresh. `SearchCompatibleAsync` filters published versions
  against the locally detected tModLoader assembly version and warns when metadata is unknown.
  Workshop-id install still works with no catalog.
- **Remaining:** the catalog is still a third-party mirror; its availability is an upstream risk.
- **Evidence:** `TerrariaModCatalogTests` covers compatibility filtering, unknown metadata, network
  then cache labels, and stale fallback; `TerrariaModsTests` covers install-by-id without a catalog.

### TER-05 - Mod name/path validation

- **Priority:** P2. **Effort:** S. **Status:** resolved.
- **Current:** `TerrariaModName` defines the internal-name grammar; separators, traversal spellings,
  control characters and overlong names are refused before `enabled.json`. Listings carry typed
  `TerrariaModIssue` rows for skipped files and duplicate Workshop identities. Enabled reads/writes
  filter invalid names.
- **Evidence:** `TerrariaModsTests` covers invalid file/name refusal, dropping invalid enabled names
  and duplicate-name diagnostics.

### TER-06 - Steam/tModLoader doctor probe

- **Priority:** P2. **Effort:** S. **Status:** resolved.
- **Current:** a module-owned read-only probe reports missing Steam, malformed app manifests, missing
  vanilla/tModLoader apps, missing mods directory, unwritable mods directory and pending tModLoader
  bootstrap. It starts no process and makes no network call.
- **Evidence:** `TerrariaDoctorProbeTests` covers missing Steam, both missing apps, a malformed
  manifest that does not hide valid apps, unwritable mods and bootstrap findings; each has a stable
  code and remediation.

### TER-07 - Terraria product depth

- **Priority:** P2. **Effort:** L. **Status:** resolved for local data and server inspection.
- **Scope:** worlds/players list/manage, tModLoader modpack import/export, server launch/config,
  game logs/crash diagnostics, target-specific readiness, Steam Workshop page/update hints.
- **Guard:** none of these may add game names to core/GUI; they stay module commands and payloads.
- **Evidence:** one generated workspace can reach every command; fake journeys cover at least world
  listing and modpack export.

## Phase 3 - Module platform and distribution

### MOD-01 - Publish and lock the public SDK

- **Priority:** P0. **Effort:** M. **Status:** resolved for the local package feed.
- **Current:** `Re.Module.Sdk` declares `2.0.0`; `check-sdk-consumer.sh` packs that exact version
  into `artifacts/sdk-feed`, restores it from a fresh cache with source mapping, and builds a
  package-only consumer. `PublicApiTests` compares the SDK public surface to a checked-in baseline;
  a deliberate baseline update and package version bump are required for shape changes.
- **Remaining:** a real external NuGet feed and semantic-version policy are release work
  (`REL-04`); this local feed is reproducible but not remotely published.
- **Evidence:** gate runs the exact-version consumer check; the API baseline test fails when the
  public surface changes without an updated baseline.

### MOD-02 - Module template and shared test host

- **Priority:** P0. **Effort:** M. **Status:** resolved.
- **Current:** `rl module new` generates a loadable module, manifest, README and tests;
  `Re.Module.Testing` exposes a real host, in-memory store/events/jobs/secrets, recording progress,
  deterministic prompt and the real CLI command runner. The generated tests run conformance plus
  load/list-commands/readiness/run-command.
- **Evidence:** `scripts/check-module-template.sh` creates a fresh scaffold through the published
  CLI, runs its generated tests, publishes the module and passes `rl module verify`; `gate.sh` runs
  the check. `tests/Re.Module.Testing.Tests` covers the host fixture, and
  `tests/Re.Module.Sdk.Tests/ModuleTemplateTests` covers overwrite and invalid-input refusal.

### MOD-03 - Manifest capabilities and compatibility

- **Priority:** P0. **Effort:** M. **Status:** resolved.
- **Current:** manifest schema 2 adds declarative `capabilities`; the shared reader accepts schema
  1-2, rejects unknown fields, invalid/duplicate capabilities, schema-1 capabilities and a newer
  host API before assembly load. Assembly contract version stays separate.
- **Decision:** capabilities are descriptive `domain:name` metadata for non-executing surfaces,
  not permission grants or runtime truth. `module list`, `module audit`, `LoadedModule` and the
  Modules page expose them; readiness/game contributions remain the runtime evidence.
- **Evidence:** `ModuleTrustTests` covers capability parsing, strict fields, schema gating and
  loader preservation; module-management text/JSON and the Flutter widget assert the payload. The
  compatibility policy is documented in `docs/module-sdk.md`.

### MOD-04 - Trust enforcement or an explicit sandbox boundary

- **Priority:** P0. **Effort:** M for the chosen branch. **Status:** resolved for the
  trusted-extension boundary.
- **Decision:** option (a). Modules remain in-process trusted code. The raw `ISecretVault` and
  `SecretsFor` factory are no longer published through `ModuleServices`; a plugin reaches only its
  scoped activation-context view. Manifest `settings` is an allowlist for
  `ModuleOptions.Configuration`, and `module list`/`audit`/`install` plus the Modules page state
  that signatures are admission control, not sandboxing.
- **Evidence:** `ScopedSecretVaultTests` proves a foreign secret reference is refused;
  `ModuleOptionsTests` proves undeclared settings are hidden; module-management tests and the
  Flutter modules page test assert the trusted-code warning. This is attenuation, not process
  isolation.

### MOD-05 - Local distribution lifecycle

- **Priority:** P0. **Effort:** L. **Status:** resolved for local distribution.
- **Current:** local directory install/verify/update/rollback/remove plus a signed local index,
  semantic version ranges, dependency resolution, retained backups, revocation-aware validation and
  a local trust history. There is no online registry, hot unload or remote package publication.
- **Work completed:** a staged candidate with an `after` edge validates against the installed set it
  will join; index install resolves dependencies first and validates the whole set before moving
  any package. Every published module now carries a real version.
- **Evidence:** `ModuleIndexTests` covers signature, staleness, digest tampering, diamond conflicts,
  dependency-first resolution and CLI install of a dependency set; `ModuleManagementTests` covers
  update/rollback, failed-update recovery, trust history and installed-`after` validation.

### MOD-06 - Shared assembly provenance

- **Priority:** P1. **Effort:** M. **Status:** resolved for packaging and runtime sharing.
- **Current:** each published module gets `provenance.json`; the gate strips host-owned platform
  copies and fails divergent shared bytes. The module load context now caches the first resolved
  module dependency by simple name, so two modules that both reference `Re.Steam` share one runtime
  identity instead of loading two copies.
- **Remaining:** a module cannot declare a new shared platform library in its manifest; adding one
  still requires a host change. Per-ecosystem `ReLib.Auth.Abstractions` version divergence remains
  a warning.
- **Evidence:** `SteamAssemblyInteropTests` loads two modules from separate folders and asserts both
  resolve the same `SteamApp` assembly; `scripts/check-module-provenance.sh --strip` remains in the
  gate.

### MOD-07 - Second external-store seam

- **Priority:** P2. **Effort:** L. **Status:** decision.
- **Current:** one concrete `Re.Steam`; no generic external-store interface.
- **Work:** wait for a second store; then add `IExternalGameClient` around discovery, install state,
  launch handoff, update and ownership without changing game modules or the core.
- **Evidence:** a fake Epic/GOG/standalone adapter plugs in with no core or GUI edits; Steam behavior
  remains unchanged.

## Phase 4 - Minecraft and Sunrise depth

### MC-01 - Real JVM full journey in the live suite

- **Priority:** P1. **Effort:** M. **Status:** resolved by the opt-in live journey.
- **Current:** `scripts/check-minecraft-live.sh` installs a real Temurin 17 into the instance, launches
  the assembled 1.20.1 client, waits for `LWJGL`, closes the real window with `WM_DELETE_WINDOW`, and
  requires exit code 0. The hermetic gate keeps the fake client.
- **Evidence:** `docs/live-minecraft.md`; the script ends with `client reached LWJGL and closed with
  exit 0`.

### MC-02 - Live vendor Java fetch/project/launch

- **Priority:** P2. **Effort:** M. **Status:** resolved by the same live journey.
- **Current:** the live script fetches the real vendor archive under its advertised digest, projects
  3766 files into the confined generation, runs `bin/java -version`, and then launches the client.
- **Evidence:** `openjdk version "17.0.15"`; Managed install reports 3766 applied files.

### MC-03 - ReLib native extraction parity

- **Priority:** P2. **Effort:** S. **Status:** resolved as an explicit assembly boundary.
- **Current:** ReLib owns Minecraft launch/native planning; the kernel must not reference ReLib or
  any `Re.Eco.*` assembly. `AssemblyBoundaryTests` fails if either boundary is inverted.
- **Evidence:** `tests/Re.Kernel.Tests/AssemblyBoundaryTests.cs` and
  `tests/Re.Eco.Minecraft.Tests/AssemblyBoundaryTests.cs`.

### SUN-01 - Port/pack instance support

- **Priority:** P2. **Effort:** L. **Status:** resolved for owned local copies.
- **Current:** `port`/`pack` records are refused with a named limitation; mod projection is not
  implemented.
- **Work:** define ported-instance ownership, content projection and conflict rules; keep
  Sunrise's own launcher data untouched.
- **Evidence:** importing a small port pack produces a playable local instance with no writes outside
  its boundary.

### SUN-02 - Sunrise snapshots, pack browser and server

- **Priority:** P2. **Effort:** L. **Status:** resolved for snapshots, local packs and server preview.
- **Current:** present/contain/mods/play; no snapshot coverage, modpack browser or server management.
- **Work:** reuse the generic snapshot vocabulary where Sunrise has a storage boundary; add module
  commands and typed payloads for the rest.
- **Evidence:** generated workspace exposes each command; fake journeys cover snapshot describe and
  one content operation.

## Phase 5 - GUI and host

### GUI-01 - Prompt-answer bridge or in-process host

- **Priority:** P1. **Effort:** XL. **Status:** resolved for streamed commands.
- **Current:** `StartCommand` pipes stdin and sets `RL_PROMPT_STREAM=1`; the child's `JsonPrompt`
  emits prompt frames, `relaunchd` emits `prompt` events, and `AnswerPrompt` writes a checked answer
  back. The shell renders a global prompt banner for confirm/ask/select/show. Bounded `RunCommand`
  remains non-interactive by design.
- **Evidence:** C# prompt transport tests, daemon prompt round-trip/stale-id tests, Flutter prompt
  banner test, and the protocol v5 handshake. A closed prompt channel fails instead of choosing a
  default.

### GUI-02 - Reusable host library

- **Priority:** P2. **Effort:** L. **Status:** open.
- **Current:** composition is executable-specific; GUI must shell through the daemon or copy wiring.
- **Work:** extract a reusable `Re.Host`-level host builder with prompt/progress/secrets/jobs and a
  typed command facade; no game names.
- **Evidence:** a small host test composes modules and runs a command without `Re.Cli.App`; desktop
  can use the same seam.

### GUI-03 - Stable packaged desktop

- **Priority:** P1. **Effort:** L. **Status:** open.
- **Current:** Linux release bundle builds; no stable versioned desktop artifact, installer or update
  path; design is intentionally basic.
- **Work:** versioned bundle, desktop entry, asset location, daemon/CLI co-packaging, first-run and
  upgrade migration; visual redesign remains separate.
- **Evidence:** install/upgrade/uninstall on a clean Linux VM; app starts the matching daemon and
  reports a coherent version.

### GUI-04 - Form vocabulary for non-standard games

- **Priority:** P2. **Effort:** M. **Status:** resolved for file/directory controls.
- **Current:** generated forms know text/enum/flag; no file picker, world picker, suggestions,
  nested lists or repeatable values.
- **Work:** add neutral control kinds/suggestions/validation to declarations; module-owned
  completion sources provide values. No game-specific Dart.
- **Evidence:** a world file/world id selectable in a generated form; invalid path is a field error.

### GUI-05 - Typed payload coverage is enforceable

- **Priority:** P2. **Effort:** M. **Status:** accepted gap.
- **Current:** command payloads are optional and flat fields can be the only machine shape.
- **Work:** define which display classes require a payload, add a test that asserts the contract for
  those commands, and keep flat fields for compatibility.
- **Evidence:** catalog/CI reports missing payloads on covered commands; GUI has no label parsing for
  those surfaces.

### GUI-06 - Consent metadata: source reach and flag dependencies

- **Priority:** P1. **Effort:** M. **Status:** resolved for declared dependencies and evidence.
- **Current:** effects and preflight exist; parameter declarations can carry `Requires` wire names,
  and the generated form disables submit with the same dependency text when one flag needs another.
  `terraria mods install --allow-launch` now declares `allow-sources` as a requirement. Raw-runner
  consent commands route through the same generated form. Preflight remains required only where a
  command declares one; effects without preflight are shown as explicit warnings.
- **Remaining:** source reach (prefix/range/default) still appears as the typed plan payload rather
  than a dedicated structured preview card.
- **Evidence:** `CatalogParam` parses `requires`, `command_catalog_test` covers it, and the generated
  form's dependency gate is exercised by the Terraria/Steam command surface; raw-runner routing is
  covered by `raw runner routes a destructive command through its consent form`.

### GUI-07 - Operation-owned timeout and external cancellation

- **Priority:** P1. **Effort:** M. **Status:** resolved for cancellation; per-effect timeout remains
  transport-bound by design.
- **Current:** `RunCommand` is bounded by `RELAUNCHD_COMMAND_TIMEOUT_SECONDS` (default 180s); declared
  long commands use `StartCommand`, whose work lives in the daemon. `daemon cancel` and the GUI's
  Cancel operation both target the operation's own token; detaching an attach view never cancels it.
  Workshop refresh determines missing content from a settled `TMOD` fingerprint, so cancel-then-retry
  requeues partial content and never enables it. External queue state is Steam's Downloads UI.
- **Evidence:** `scripts/check-daemon-attach.sh` proves detach leaves work running and cancel reaches a
  terminal; `OperationSessionHostTests.Detaching_an_attach_view_never_cancels_the_operation`;
  `TerrariaModsTests.CancelThenRetryRequeuesPartialContentAndNeverEnablesIt`.

### GUI-08 - Core-daemon operation follow end to end

- **Priority:** P1. **Effort:** S. **Status:** resolved.
- **Current:** `attach --follow` and Tools attachment exist. The real CLI/daemon journey now submits a
  diagnostic operation, detaches a live view with SIGTERM, verifies the work still runs, then cancels
  it and verifies the terminal state.
- **Evidence:** `scripts/check-daemon-attach.sh`, run by `gate.sh`; controller/widget tests cover the
  GUI's attach and reconnect.

### GUI-09 - Raw-runner parity

- **Priority:** P2. **Effort:** S. **Status:** partial.
- **Current:** Tools raw runner resolves catalog execution but does not provide plan/payload-specific
  rendering for every command.
- **Work:** use the same preflight/consent/result path as generated forms, or mark raw runner as an
  explicitly low-level escape hatch with no consent guarantees.
- **Evidence:** a raw long install routes to an operation and a raw read shows its typed payload.

## Phase 6 - Kernel, operations and performance

### KERN-01 - Durable operation checkpoints and mid-operation resume

- **Priority:** P2. **Effort:** XL. **Status:** deliberate gap.
- **Current:** recovery reconciles interrupted effects, not remaining work; operations surface
  `recoveryrequired`.
- **Work:** add checkpoint model inside reconciliation; resume only after effect recovery, with
  idempotent steps.
- **Evidence:** crash during a multi-stage install resumes remaining stages without repeating an
  indeterminate process effect.

### KERN-02 - Sandboxed step executor

- **Priority:** P1. **Effort:** XL. **Status:** open.
- **Current:** reconciliation steps and plugin code run in the host process; child games cross the
  process boundary, but that is not isolation.
- **Work:** out-of-process step executor with capability grants and a typed RPC; do not present it as
  done until secrets/filesystem/process boundaries are tested.
- **Evidence:** a hostile fixture step cannot read an un-granted secret or path; gate proves denial.

### KERN-03 - User-data seals from ecosystem declarations

- **Priority:** P2. **Effort:** M. **Status:** resolved.
- **Current:** reconciliation, launch and snapshot consume `IStorageBoundaryProvider.SealedSubtrees`;
  restore is confined to those roots and refuses a manifest target outside them.
- **Evidence:** `ReconciliationWorkflowTests.RepairRestoresManagedStateWithoutChangingSealedData`,
  `SnapshotProductTests.DescribeReportsTheSealedCoverageThroughTheGenericVerb`, and
  `SnapshotRestoreConfinementTests` prove both the positive and negative boundary.

### KERN-04 - Enumeration vocabulary

- **Priority:** P2. **Effort:** M. **Status:** resolved for the generic contract.
- **Current:** `re.vocab/enumerable@1` has a bounded `EnumerationRequest`/`EnumerationPage` contract;
  `rl list --kind <kind>` routes through the kind's exported `IEnumerableSubject`. The sample
  ecosystem proves a third-party kind works with no game-specific command. Minecraft/Terraria can
  adopt the verb for their own subjects when their module surfaces need it.
- **Evidence:** `SubjectInspectionCommandTests.ListRoutesThroughTheEnumerableVerb` and the sample
  provider; `KindsCommand` continues to advertise the aspect only when claimed.

### KERN-05 - Incremental store reachability

- **Priority:** P2. **Effort:** L. **Status:** resolved with a fail-closed whole-input cache.
- **Current:** `store collect` hashes every input a plan reads (metadata cache tree, instance
  descriptors, both desired-state generations, snapshots) into a durable key. A matching key returns
  the previous address set without planning; a miss, unreadable cache, failed hash or failed write
  falls back to the full sweep. The cache is an accelerator, never a source of truth.
- **Evidence:** `ReachabilityCacheTests.AnUnchangedInputSetUsesTheDurableReachabilityCache` proves a
  warm repeat returns the same addresses without planning (the first cold sweep may converge once as
  it fills the metadata cache); the full sweep remains the authority on any unmatched key.

### KERN-06 - Adaptive barrier concurrency

- **Priority:** P2. **Effort:** M. **Status:** resolved for bounded adaptation.
- **Current:** the fixed ceiling remains `MaxConcurrency=4`; completed-step duration lowers or raises
  the target for the next barrier within that ceiling. The current barrier never changes worker
  count under load, so cancellation and dependency ordering stay deterministic.
- **Evidence:** `AdaptiveConcurrencyTests` covers slow/fast target changes and both bounds; existing
  `BarrierConcurrencyTests`/`BarrierDependencyTests` remain green.

### KERN-07 - Cross-volume store boundary

- **Priority:** P2. **Effort:** M. **Status:** resolved by requiring same-volume placement.
- **Current:** `LocalRealm.Features.SameVolume` is an observed fact; `ReconciliationPlan` carries it,
  and an effect plan that would write refuses with `reconciliation.cross-volume` before any effect
  when the store and world are on different volumes. Unknown (non-Linux or unreadable mount table) is
  not treated as a mismatch. The doctor still reports the boundary for diagnosis.
- **Evidence:** `RealmVolumeTests` observes both one-volume and `/dev/shm` cross-volume realms;
  `ReconciliationWorkflowTests` asserts the plan exposes the feature. The refusal is fail-closed and
  tells the operator to relocate the store.

### KERN-08 - Machine-mode failure visibility

- **Priority:** P2. **Effort:** S. **Status:** resolved.
- **Current:** a result-shaped machine failure writes one `rl: error: ...` line to stderr while stdout
  remains the JSON envelope; exception failures keep their existing diagnostic path.
- **Evidence:** `CliAppTests.Json_ResultFailure_AlsoWritesAnActionableStderrLine` parses stdout and
  asserts the stderr message.

## Phase 7 - Security, metadata and cleanup

### SEC-01 - Governed metadata decision

- **Priority:** P2. **Effort:** M. **Status:** resolved by removal.
- **Current:** the unused `Re.Application.Metadata` transport and the body half of
  `LocalMetadataCache` were removed. The cache-root `InspectHealth` probe remains live for the doctor.
  Production metadata reads continue through the ecosystem's own engine.
- **Decision:** do not keep an unreleased transport that looks like enforcement. Removing it required
  `Re.Module.Sdk` 2.0.0 because the bundled `Re.Application` surface changed; the local package
  consumer check was updated to the exact new version.
- **Evidence:** `MetadataCacheHealthTests` covers the remaining probe; the SDK consumer check packs
  and restores `2.0.0`; no source reference to the removed namespace remains.

### SEC-02 - Secret attenuation for modules

- **Priority:** P0 if third-party modules are supported before sandbox. **Effort:** L.
- **Status:** accepted for trusted in-process modules; full environment isolation is sandbox work.
- **Current:** raw `ISecretVault` is absent from `ModuleServices`; activation gets a scoped vault;
  manifest `settings` scopes configuration; host-owned services are sealed before `Register` so a
  module cannot replace account providers, paths, jobs or the store. Registration failures become
  load diagnostics. `docs/security.md` states the remaining exposure.
- **Remaining, by construction:** in-process code can call `Environment.GetEnvironmentVariable`,
  open files or start processes. No API-level allowlist can change that. Account binding is a
  selection convenience, not authorization against hostile code. `KERN-02` (out-of-process executor)
  is the only honest closure.
- **Evidence:** `ModuleServicesTests` proves sealed services refuse replacement while allowing a
  new key; `ScopedSecretVaultTests` proves a foreign secret reference is refused;
  `ModuleOptionsTests` proves undeclared settings are hidden. The limitation is documented in the
  dedicated security page, not implied away.

### SEC-03 - Package revocation and trust store

- **Priority:** P0. **Effort:** M. **Status:** resolved for local pinned deployments.
- **Current:** a signed revocation list (`RL_MODULE_REVOCATIONS`) is verified with the pinned key,
  honors an offline grace window and is matched before assembly load. Signed revocation entries may
  select id, version and/or assembly digest. `<module-root>/.trust/modules.json` records accepted
  digests under a lock; `module audit` reports revoked packages, hand-copied digests and signer
  changes. A missing or expired-beyond-grace list refuses pinned startup.
- **Remaining:** an online revocation feed, cross-machine trust-store sync and signed publisher key
  rotation are distribution-service work.
- **Evidence:** `ModuleTrustTests` covers revocation, tampering, staleness, grace and missing config;
  `ModuleManagementTests` covers trust-history recording, tamper findings, corrupt-store visibility
  and rollback records; `module audit` exposes both states through text and payload.

## Phase 8 - Release, platform and CI

### REL-01 - Windows native build and smoke

- **Priority:** P1. **Effort:** L. **Status:** blocked by host; documented in `docs/runbook.md`.
- **Current:** Windows runner exists; no build on native host; daemon sockets, Secret Service
  equivalent, process supervision and file paths unverified.
- **Work:** build Windows release on Windows runner, start GUI, start daemon, create offline account,
  create/launch a fake or real instance, inspect logs; add packaging smoke.
- **Evidence:** workflow run artifact + start log on a clean Windows image.

### REL-02 - macOS native build, signing and notarization

- **Priority:** P1. **Effort:** L. **Status:** blocked by host; documented in `docs/runbook.md`.
- **Current:** macOS runner exists; Keychain, sockets, process tree and bundle signing untested.
- **Work:** build/sign/notarize, run Gatekeeper check, start GUI/daemon, use Keychain-backed secret
  refusal/availability, create and launch a fake instance.
- **Evidence:** notarized artifact opens on a clean macOS host; failure modes are documented.

### REL-03 - Linux packaging breadth

- **Priority:** P2. **Effort:** M. **Status:** resolved for tarball and desktop package lifecycle.
- **Current:** the CLI tarball installs/upgrades/uninstalls without leftovers; the desktop package
  has a versioned bundle, `.desktop` entry, icon, user install/uninstall and a gate check. No
  Flatpak/Snap/deb package exists, and the clean-VM GUI start was not executed here.
- **Remaining:** a distro-neutral package format and clean-VM install/upgrade proof.
- **Evidence:** `check-linux-package.sh` covers install → upgrade → uninstall; `gate.sh` runs it and
  `check-desktop-package.sh --build`; `install-desktop.sh` covers user-level install/uninstall.

### REL-04 - CI reproducibility and remote

- **Priority:** P0. **Effort:** M. **Status:** blocked; no remote configured, recorded in `docs/runbook.md`.
- **Current:** no remote; `launcher-core`/ReLib commit pins are placeholders in CI.
- **Work:** configure remote, pin exact tested revisions, make CI run the same gate, upload release
  artifacts, tag the release, verify a fresh clone reproduces it.
- **Evidence:** a clean checkout on another machine runs the gate and produces the same versioned
  artifacts; push/tag recorded.

### REL-05 - Real external integration suite

- **Priority:** P1. **Effort:** L. **Status:** resolved for documented opt-in coverage.
- **Current:** fake Steam journey is in the gate; real Steam/tModLoader and live endpoints are opt-in.
  `./live.sh 'Category=Live&Dependency=Steam'` discovers and reads the host Steam/Terraria manifests
  without launching Steam and writes `artifacts/live-report.txt` with commit, filter and tool
  versions. JVM/Mojang/Adoptium cases remain opt-in.
- **Remaining:** real Workshop download/launch, real tModLoader mod scan and the assembled Minecraft
  client journey; native Windows/macOS live runs.
- **Evidence:** the Steam live filter passed on this host (2 tests); matrix in
  `docs/integration-matrix.md`; report file is written after a successful run.

### REL-06 - GUI visual and accessibility pass

- **Priority:** P2. **Effort:** L. **Status:** intentionally deferred.
- **Current:** basic usable surface; design will be replaced.
- **Work:** once functional seams settle, replace visual design; keyboard/focus/screen-reader,
  empty/error/loading states, 1280x720 and 4K, no game names.
- **Evidence:** visual regression/screenshot review and accessibility checks; no product rule changes.

## Phase 9 - Documentation truth

- **DOC-01** Resolved: `known-gaps.md`, `nonstandard-game-integration.md` and this backlog now
  name the removed metadata seam, signed index, revocation/trust history, bootstrap, adaptive
  barriers and remaining external blockers without stale "no update/rollback" text.
- **DOC-02** Resolved: `docs/module-sdk.md` includes the signing recipe, canonical payload, signed
  index/range grammar, update/rollback and the exact-version consumer check.
- **DOC-03** Resolved: `docs/runbook.md` covers Linux install/upgrade/uninstall, desktop packaging,
  daemon paths, module rollback and marks Windows/macOS unverified.
- **DOC-04** Resolved: `docs/integration-matrix.md` maps Steam, tModLoader, JVM, Mojang, Adoptium,
  Sunrise and catalogs to gate/opt-in/manual status and known upstream failures; `live.sh` writes a
  host/version report.
- **DOC-05** Resolved: `docs/security.md` is the dedicated "trusted extensions, not a sandbox" page;
  README and module docs link to it.

## Suggested execution order

1. **Close truth gaps first:** GAME-01/02/05/06/07, TER-02/03/04/05, GUI-06/07/08.
2. **Make module distribution safe:** MOD-01/02/03/04/05/06, SEC-02/03.
3. **Add missing game depth:** TER-01/06/07, SUN-01/02, MC-01/02/03.
4. **Finish GUI/host:** GUI-01/02/03/04/05/09, KERN-02/03/04/05/06/07/08.
5. **Clean and release:** SEC-01, REL-01/02/03/04/05/06, DOC-01..05.
6. **Only then** tag the full marathon and push; no release claim before the native gates are real.

## Explicit non-goals / accepted risks until changed

- Terraria remains Steam-only; no standalone or GOG fallback.
- The launcher does not become a Steam credential or store implementation.
- Modules remain trusted startup code until a separately approved out-of-process executor exists;
  MOD-04 chose explicit attenuation and wording, not isolation.
- **No module sandbox in the first product phase.** Out-of-process execution with capability RPC is
  deferred because it changes the module execution contract and needs a language-agnostic worker
  boundary. Keep the trusted-extension wording; do not add UI or docs that imply isolation.
- **WASM/WASI is a future sandbox candidate, not a retrofit.** A guest module could receive only
  explicitly imported host functions for files, network, process launch and secret use, with the
  host enforcing quotas and capabilities. It cannot run the existing .NET `ILauncherModule`
  assemblies unchanged, so this would be a separate module class with its own ABI; do not present
  it as isolating today's modules.
- **Rust is an option, not a commitment.** A future Rust host can replace the core implementation
  behind the existing command catalog, typed payloads, daemon protocol and module manifest. Do not
  bake Rust-specific assumptions into modules or the GUI now; the current .NET module contract is
  the seam to preserve.
- Permissions remain advisory; SEC-02 documents the trusted-code boundary rather than claiming isolation.
- Online authentication requires network, provider ids and Linux Secret Service; no plaintext
  fallback.
- No game-specific core/GUI code: all new game work lands in modules and declarations.
- No hot unload or online registry under the current local-distribution contract; add only with
  MOD-05.
- Visual design is separate from the functional marathon.

## Current blockers and decisions

- **No git remote:** REL-04 cannot be completed, so no push/tag/reproducible CI claim.
- **No Windows/macOS host:** REL-01/02 and the native parts of GAME-06/REL-05 remain outside this
  workstation; native runner execution is required.
- **Steam ownership:** local files cannot prove licenses; keep `unknown` and authoritative launch
  refusal until a supported API exists.
- **Module trust boundary:** MOD-04 chose the trusted-extension branch: scoped secrets, scoped
  configuration and explicit install/UI warnings. A true sandbox still requires a separate process
  and capability RPC; signatures must not be marketed as isolation.
- **Metadata seam:** SEC-01 needs a delete-vs-wire decision; the current docs mark it unreleased.

## Evidence log

Append a line to this section for every closed item:

```text
YYYY-MM-DD ID status - command/test/artifact evidence
```

- 2026-11-26 baseline - app gate 1169/0, core 17/0, daemon 22, Flutter 29, SDK package consumer.
- 2026-11-26 batch verification - app gate 1181/0, core 17/0, daemon 22, Flutter 31; installed
  `rl 0.0.0-preview.0.34`. Real `rl terraria status` reports `Last Steam login: HoSHIZA
  (4eckerrr)`, build ids `26902183`/`26394429`, while ownership remains unverified. Real
  `rl --json overview` carries `installEvidence` for Terraria.
- 2026-11-27 MOD-02 - `rl module new`, `Re.Module.Testing` and generated conformance tests added;
  the template check builds, tests, publishes and verifies a fresh module without editing the
  platform.
- 2026-11-27 MOD-04 - chose the explicit trusted-extension boundary: module contract 3 removes the
  raw vault/foreign-vault factory from `ModuleServices`, manifest settings scope configuration,
  and module list/audit/install plus the Modules page carry the trusted-code warning. Gate 1200/0;
  Flutter analyze clean and 32 tests passed. This is attenuation, not process isolation.
- 2026-11-27 MOD-03 - manifest schema 2 adds declared capabilities; the shared reader rejects
  unknown fields, unknown schemas, newer host APIs, malformed/duplicate capabilities and schema-1
  capabilities before load. `module list`/`audit`, `LoadedModule` and the Modules page expose the
  declarations; gate 1207/0, Flutter analyze clean and 32 tests passed; installed artifact reports
  the six modules' capabilities without executing them.
- 2026-11-27 MOD-01 - the SDK consumer gate now packs the declared `1.0.0` package into
  `artifacts/sdk-feed`, restores that exact version from a fresh cache with source mapping, and
  builds a package-only consumer. `PublicApiTests` locks the SDK surface against a checked-in
  baseline; gate 1208/0. A remote feed remains REL-04.
- 2026-11-27 MOD-05 (slice) - `module update` and `module rollback` retain `.backups/<id>/<timestamp>`
  (max three), validate the restored directory through the production loader/trust policy, and keep
  a failed update on the previous bootable tree. Real installed-CLI journey: install 1.0.0 → update
  2.0.0 → rollback 1.0.0 → remove, with backup cleanup; gate 1213/0.
- 2026-11-27 MOD-06 (packaging slice) - the gate cleans Release outputs, publishes modules, strips
  host-owned platform copies, writes `provenance.json`, and fails on divergent shared-library
  bytes. The installed artifact keeps its game commands after stripping; gate 1213/0. Per-ecosystem
  `ReLib.Auth.Abstractions` divergence is reported as a warning; loader-level interop remains.
- 2026-11-26 prompt bridge verification - app gate 1186/0, daemon 24, Flutter 32; protocol v5
  handshake and prompt event/answer path are covered; prompt-enabled CLI and desktop bundle built.
  A real `rl --json` run with `RL_PROMPT_STREAM=1` emitted a loader select and download confirm;
  answering the select and declining the confirm produced "Downloads were not approved" without
  installing anything. A live `relaunchd` v5 session started the same command, received both
  prompt events, accepted both `AnswerPrompt` calls, and emitted the terminal failure.
- 2026-11-26 preflight - core/app catalogs project `preflight`; widget consent gate passes.
- 2026-11-26 GAME-02 - `TerrariaLaunchOutcome`/product/Flutter tests; accepted and rejected Steam
  launches are typed, previews have no outcome, and no surface fabricates an exit.
- 2026-11-26 GAME-01 - Steam manifest evidence flows through readiness, overview JSON, daemon,
  protocol and the workspace build label; no progress is synthesized.
- 2026-11-26 TER-03 - Workshop settlement requires a `TMOD` header, no transient files and a stable
  fingerprint; partial content is not enabled.
- 2026-11-26 GAME-07 (partial) - last remembered Steam login is read-only evidence in status;
  ownership and current session remain explicitly unknown.
- 2026-11-26 GAME-05 - Home only prompts for an account when an installed module consumes one;
  Terraria-only install is covered by a widget test.
- 2026-11-26 GUI-01 - streamed prompt bridge: JSON stderr/stdio child transport, daemon
  prompt/answer RPC, checked prompt ids, protocol v5, global Flutter prompt banner.

See `docs/final-audit.md` for the definition-of-done audit and residual blockers.
