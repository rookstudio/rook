# Hytale module → Rook SDK friction report

Date: 2026-12-04. This is the curated English version of the local retrospective written during the
first Hytale module pass. The original was not committed because repository content is English-only;
local environment details are omitted. Section numbers follow the original so ledger citations stay
stable.

The module was built, installed into a real `rl`, exercised signed and unsigned, and gated. It
worked, but the game code was roughly six thousand lines, a significant part of it compensating for
missing SDK seams. This report records those seams; the ledger records the ones that produced a
platform change.

## What worked

- `ILaunchable` + `LaunchWorkflow` + kernel consent: preview, explicit `--allow-launch`, a journal
  and a storage boundary.
- `IStorageBoundaryProvider` and `ISnapshotable`: ownership and snapshot scope applied to a real
  game.
- `FetchView`/`ProductPresentation`: a usable terminal surface without a game-specific UI.
- The `Re.Eco.*` domain / `Re.Module.*` product split.
- Deterministic packaging and provenance.
- The module loader's collectible `AssemblyLoadContext` and reload path.

## 1. Trust, ABI, launch ownership

### 1.1 Trust and capability disagreed

An unsigned module loaded in permissive trust and `status` worked, but `play` refused with "no
installed ecosystem claims the process verb". The module caught that string and launched directly,
so a diagnostic became control flow. `ModuleTestHost` always registered modules as `Signed`, so the
production disagreement was invisible in tests. The platform now lets permissive trust contribute
subject kinds and launch, keeps pinned trust refusing unsigned packages, returns a typed
`LaunchRefusal`, and exposes the trust level to the test host.

### 1.2 No pre-load ABI admission

A module built against `Re.Module.Contracts` 1.1.0 installed into a 1.0.0 host and died at assembly
load. `minHostApi: 1` did not distinguish the contract version from the assembly version the module
binds to. Contract 2 now inspects the module and its dependencies before load and reports the
launcher, module-contract and contracts-assembly versions separately.

### 1.3 No supervised launch for product modules

`LaunchWorkflow` required a `SubjectKindDeclaration` with `Aspects.Launchable`. A product module
without that contribution had no public way to use the kernel process supervisor, so the module kept
a direct `Process.Start` fallback behind `--allow-launch`. Typed refusals and the shared launch path
removed the string match; a supervised process surface for product-only modules remains a design
question.

### 1.4 One global trust anchor

A single global trust key replaced the official one, so official modules and a locally signed
module could not be trusted at the same time. The platform now verifies against an ordered key set
with key ids, supports per-module pinning, and shows verification in `rl module list` and
`rl doctor`.

### 1.5 Module state was process-local

Hytale state was a JSON file with `SemaphoreSlim` and temp/move. That holds inside one process, but
the CLI, daemon and worker processes could overwrite `state.json`. `IStoreAtomic` now provides
insert-if-absent and read-modify-write, and the SQLite store implements it. Hytale and Sunrise keep
typed state on that contract with a fail-closed legacy import.

## 2. Status, launch and platform services

### 2.1 Readiness and the launcher card duplicated one model

`IEcosystemReadiness` and `ILauncherGame` carried the same summary, steps and install evidence in
two types, with two ids on one object. One `IGameStatus`/`GameStatus` and `AddGame` replaced both.

### 2.2 The instance view was one game's model

`LauncherInstanceView` required `GameVersion`, a loader and a Java policy. SS14 has no instances;
Hytale has no Java or loader. Both set `ContributesInstances = false` and lost their card. The
neutral model now carries `SelectedSubject` and `Facts`, and game-specific detail is a fact or a
typed payload.

### 2.3 Game cards could not appear after startup

`ILauncherGame` was registered at startup. Steam read its catalog once; Hytale created instances
later through commands. A `GameStatusRegistry` now queries providers on demand, so a module can
publish cards after startup.

### 2.4 The launch description had no environment

`LaunchDescription` carried the executable, arguments, areas, secrets and hooks, but not the
environment. `DescribeAsync` and `StartAsync` assembled it twice; Hytale built `LD_LIBRARY_PATH`
twice because of the direct fallback. `LaunchDescription.Environment` now carries the non-secret
environment.

### 2.5 Preview did not return the approved description

Preview returned consent text and a result, but not the `LaunchDescription`; a surface that wanted
the exact argv had to call `DescribeAsync` again. `LaunchPreview` now carries the description, the
consent and the effects, and the approved launch uses that exact description.

### 2.6 Offline identity was spread across layers

The launch identity was one opaque string; offline profiles needed a name, UUID and profile id.
`IOfflineIdentities` now provides per-consumer UUIDs with atomic account writes.

### 2.7 Storage, snapshot and presentation had no shared resolver

Hytale's storage, snapshots and settings each resolved subject → instance → paths. A snapshot once
picked the game directory instead of user data. The shared platform seams now resolve the same
scope; a richer typed `InstancePaths` model remains a possible refinement.

### 2.8 External install and import had no seam

`HytaleDiscovery` grew to 647 lines covering the official launcher, Flatpak, HyPrism, hrs, an
explicit root, `Meta.json`, `config.json`, path inference, Windows `LocalAppData` and Java. There is
still no public `IExternalInstallProvider`/`ILauncherImportSource`; this is recorded as an open
friction.

### 2.9 Java, process, environment and time were game-local

Hytale probed Java itself, scanned processes, read environment variables and used
`DateTimeOffset.UtcNow`; tests needed real binaries and shell scripts. `IPlatformEnvironment`,
`IProcessQuery`, `IJavaRuntimeProbe` and `TimeProvider` now carry those services.

### 2.10 Consent was descriptive metadata

`ParamEffect` and `OptionAttribute.Requires` describe an effect, but the handler manually checked
`--allow-write`, `--yes`, `--allow-launch` and `--allow-delete` in five places. A central
`IConsentGate` is still open.

### 2.11 Command registration was hand-written

Twenty commands produced twenty command classes, twenty-two input records, twenty switch branches,
fourteen payload records and string payload type names. Dynamic command sources cover commands that
appear after startup; assembly scanning, a typed handler and a payload attribute remain open.

### 2.12 One result had three representations

Status and doctor paths built `ResultField`, `FetchSection` and a typed payload, repeating the same
values. A shared status-page builder is still a possible refinement.

### 2.13 Doctor findings had no details

`DoctorFinding` carried a code, severity, remediation and disposition, but not the path, version or
evidence. Typed product errors and sanitized doctor details now carry more context.

### 2.14 Errors and refusals lost their code

`ProductCommandResult.Failure(string)` dropped the code, next step and remediation; `Refusal`
existed but game commands used `Failure`. Typed `ProductError` with code, message, next and details,
plus a daemon-side parser, now preserve the distinction.

## 3. Packaging

### 3.1 The test host did not reflect production

`ModuleTestHost` always registered modules as `Signed`, did not seed product paths, launch or HTTP,
and ignored some options. It now exposes the trust level, seeds standard services and provides
process, environment and prompt fixtures.

### 3.2 Conformance checked declarations only

`ModuleConformance` did not activate a module, execute a command or serialize a payload. Async
conformance with a JSON smoke of each command remains a direction.

### 3.3 The game template was a hello world

The template had one command and no subject kind, launch, storage, snapshot, payload or doctor. A
full game template and the install-and-invoke gate are now in place.

### 3.4 The shared contract assembly shipped inside modules

The installed package contained `Re.Module.Contracts.dll`. The shell provenance classifier called
it a module while the C# sharing policy called it shared. One classifier now puts
`platform-contract` before `Re.Module.*`; `--strip` removes shared copies and fails if one remains.

### 3.5 Packaging assumed `linux-x64`

The package script always published for one runtime. Portable and per-RID packaging are now
supported.

### 3.6 Module metadata was duplicated

The manifest, project version, registry entry, source document and README were maintained by hand.
Generation and equality checks remain desirable.

### 3.7 The manifest had no schema

`entry`, `assembly`, `settings` and `capabilities` were free strings; `minHostApi` was not tied to
the ABI. A JSON Schema and a build check remain desirable.

### 3.8 The old install root was abandoned

After the `relauncher` → `rook` rename, old accounts, modules and `product.db` stayed behind and the
new CLI opened a clean profile. Rook now selects a profile explicitly and refuses schema 0 rather
than migrating silently; the ledger records this as an accepted decision.

### 3.9 `rl --version` hid the contract version

It printed the launcher version only. It now prints the launcher, module-contract and
contracts-assembly versions.

## 4. Where the module overcompensated

### 4.1 `HytaleOperations` was 1,025 lines

Status, instances, profiles, mods, worlds, import, doctor, launch preview, kernel launch and the
direct fallback shared one file. Splitting it into handlers is still worthwhile.

### 4.2 `HytaleGame` was 563 lines

Status, setup, add-instance, HyPrism import, candidate resolution and user-data resolution shared
one class. It should be services.

### 4.3 `HytaleDiscovery` was 647 lines

Three providers plus explicit root and path inference. It is the symptom behind the open external
install seam (`FR-0017`).

### 4.4 `HytaleCommands` was 503 lines

Twenty commands in one file, each with an input record and a registration call. It is the symptom
behind the open command-registration entry (`FR-0019`).

### 4.5 `HytalePayloads` was 177 lines

Fourteen view records mapped almost one-to-one from the domain model.

### 4.6 One result had three representations

Fields, sections and a typed payload repeated the same status values. A status-page builder remains
a possible refinement.

### 4.7 There were two launch paths

The kernel path and the direct `Process.Start` fallback coexisted. Production should have one; the
fallback is gone.

### 4.8 Readiness and next-step duplicated the status

`HytaleReadiness` and `HytaleNext` repeated summary and next; one status should return
ready/summary/next/steps.

### 4.9 Module state

`HytaleState` was 471 lines of bespoke JSON, schema, atomic writes and id checks: a copy of the
pattern already used by Sunrise and Valheim. It is now on `IStoreAtomic`; the per-game copy is gone.

## Resolution status

| Report | Finding | Ledger |
|---|---|---|
| 1.1 | Trust and capability disagreed | `FR-0002` fixed |
| 1.2 | No pre-load ABI admission | `FR-0001` fixed |
| 1.5 | Module state was process-local | `FR-0007` fixed |
| 2.1, 2.2 | Readiness/instance model was one game's | `FR-0006` fixed |
| 2.3 | Game cards were a startup snapshot | `FR-0011` fixed |
| 2.4, 2.5 | Launch environment and preview | `FR-0003` fixed |
| 2.8 | External install/import seam | `FR-0017` open |
| 2.10 | Consent metadata | `FR-0018` open |
| 2.11 | Command registration | `FR-0019` open |
| 3.4 | Shared contract DLL in modules | `FR-0008` fixed |
| 3.8 | Legacy install root | `FR-0016` accepted |
| 4.9 | Per-game state copy | `FR-0007` fixed |

## Verification

The follow-up platform pass ran the core and launcher gates, all game suites, the Steam and Library
suites, and an isolated published `rl` that loaded the new Hytale package and reported ABI 2. The
remaining open items are tracked in the ledger and in `rook/docs/known-gaps.md`.
