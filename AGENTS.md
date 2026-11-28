# ReLauncherEx launcher — development conventions

## Repo layout (sdk/app split)

Two repositories in `/home/hoshi/Projects/ReLauncherEx/`:
- `launcher/` (this) — the app: `Re.Host` (the meeting broker), `Re.Kernel` (convergence
  layer: journal, plan, realms, capability broker), `Re.Cli.UiKit`, `Re.Cli`, `Re.Cli.App`
  (the `rl` binary), `Re.Modules` (startup module contract), `Re.Product` (shared product
  contracts), four sample plugins under `samples/`, and shipping game modules under `modules/`.
  Game modules are published separately from the launcher archive; the release gate must keep the
  base artifact game-free and smoke a package installed into `$XDG_DATA_HOME/relauncher/user-modules`.
- `launcher-core/` — the SDK: `Re.Abi`, `Re.Kernel.Contracts`, `Re.Contracts.Commands`,
  `Re.Contracts.Games`, `Re.Vocab.Core`, `Re.Testing` (conformance stub-host).
- `registry/` — metadata-only official registry: module entries, canonical registry signing and
  package staging. It references launcher release artifacts and never ships launcher code.

Samples: `Re.Sample.Mods` is an ordinary plugin, `Re.Sample.Managed` owns its bytes and is
reconcilable, `Re.Sample.Foreign` claims no `reconcilable` (payload behind DRM),
`Re.Sample.Backup` names no game and serves both of the others
(`Re.Host.Tests/CrossEcosystemPayoffTests`). They are test fixtures, not shipping modules.

Game modules: `Re.Module.Minecraft` and `Re.Module.Sunrise` are separate assemblies discovered
from `modules/` at startup. A module owns its command root (`minecraft`, `sunrise`), product
plugins, doctor probes and daemon operation kinds. The core (`Re.Cli.App`, `Re.Cli`,
`Re.Application`, `Re.Kernel`, `Re.Platform.Local`) must not reference a game project, game
namespace or game command. Adding a game is a module plus manifest, never a core edit.

Account modules are separate from games: `Re.Module.Accounts` owns the global `account` root,
offline identity, durable store and per-consumer bindings; `Re.Module.Accounts.Microsoft` and
`Re.Module.Accounts.ElyBy` are optional providers. Games consume `Re.Accounts.IAccountDirectory`
and `IAccountSessionBroker`; they must not reference a provider module or a provider-specific
account type. The account contract is `src/Re.Accounts`, not a game module. See
[`docs/accounts.md`](docs/accounts.md).

Modules are trusted startup code; signature verification, sandboxing and hot unload are not
implemented.

Dependency rule: **SDK never references the app. App references SDK** — by project-ref at
`../../../launcher-core/src/...` (relative to `src/<proj>/`) in development, by nupkg on
publish. `Re.Cli.App` uses app-local in-memory services (`Re.Cli.App.InMemory`), never
`Re.Testing`. The gated app tests are `Re.Host.Tests`, `Re.Cli.Tests`, `Re.Kernel.Tests`,
`Re.Eco.Minecraft.Tests`, and `Re.Acceptance.Tests`; `Re.Live.Tests` remains outside
`launcher.slnx` and the hermetic gate.

## Build and test

- `./gate.sh` — the single authority on green: the SDK's gate first
  (`../launcher-core/gate.sh`), then this build with warnings as errors, every hermetic suite
  including the crash harness and vertical acceptance proof, the zero-skip baseline in both
  directions, and the published `linux-x64` executable smoke. `--app-only` skips the SDK when
  the SDK is known green and only app code changed.
- `dotnet build` — 0 warning / 0 error (`TreatWarningsAsErrors`).
- `dotnet test` — no regressions; approval tests must not turn red without an ABI change.
- `./live.sh [filter]` — the opt-in live suite (`Re.Live.Tests`), outside `launcher.slnx` and the
  gate: proofs that reach the real Mojang endpoint (metadata pin, live-vendor managed Java) and a
  real JVM under Xvfb. Run by hand before a release or when a publisher contract may have drifted;
  a missing dependency is a loud failure, never a skip, so "could not check" never reads as passed.
- Working directory: `/home/hoshi/Projects/ReLauncherEx/launcher/`.

## Git: semantic commits

One commit = one logical change; commit or leave working debris alone. Format:

```
<type>(<scope>): <short imperative description>
```

- `type`: `feat`, `fix`, `refactor` (no behavior change), `test`, `docs`, `chore`, `build`.
- `scope`: `abi`, `host`, `cli`, `testing`, `contracts.games`, `approval`, `repo`.
- Body only when it adds context: resolution, gate, reason.
- Description: imperative, single, concrete. No "wip", "fix test", "oops".
- Main branch `master`; feature work on short kebab-case branches, merged after green gates.

## Hard boundaries

- **`Re.Abi` public surface is locked by checks** (approved API file + domain-grep; no numeric
  type budget since `launcher-core` ADR 0006). No public API change without a deliberate decision;
  dispatcher/internals are internal Re.Host API.
- **Contract packages**: interfaces/records/static points only, zero implementation (§12.3).
- **`Re.Host` is invisible to plugins** (hard-lint §3). A plugin references only contract
  packages.
- Wire-first: immutable positional records, no setters, CancellationToken in async.
- **`Re.Cli` and `Re.Cli.UiKit` are packable; Respect.CommandLine arrives through three
  `ProjectReference`s into `../../Respect.CommandLine`.** A cross-repository project
  reference does not survive packing: before publishing each must become a
  `PackageReference` with a matching entry in `Directory.Packages.props`.

## Project docs

- `README.md` / `CONTRIBUTING.md` / `SECURITY.md` — the OSS front door: what this repository
  is, how to build and gate it, how to report problems. Human-facing; `AGENTS.md` stays the
  working rulebook.
- `docs/canon.md` — the ten invariants with each proof's location, the enforced success
  signs, dated amendments. An invariant is never deleted to make the suite green.
- `docs/known-gaps.md` — what the repo deliberately does not do, with the price of closing
  each. A new deliberate omission goes here in the same commit that makes it.

The slice narrative is the git history, not a file. What survives a slice is a canon
amendment, a gap entry, or a test — nothing needs a third place to live.

**Repository content is English.** Docs, comments, commit messages, test names: no Cyrillic
anywhere in a tracked file.
