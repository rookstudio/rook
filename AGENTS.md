# ReLauncherEx launcher — development conventions

Rules for humans and agents working in `launcher/` (a git repository).

## Repo layout (sdk/app split)

Two repositories in `/home/hoshi/Projects/ReLauncherEx/`:
- `launcher/` (this) — the app: `Re.Host` (the meeting broker), `Re.Kernel` (the convergence layer:
  journal, plan, realms, capability broker), `Re.Cli.UiKit`, `Re.Cli`, `Re.Cli.App` (the `rl` binary),
  plus four sample plugins under `samples/`. What a user downloads.
- `launcher-core/` — the SDK: `Re.Abi`, `Re.Kernel.Contracts`, `Re.Contracts.Commands`,
  `Re.Contracts.Games`, `Re.Vocab.Core`, `Re.Testing` (autonomous conformance stub-host). What a
  plugin author references.

The four samples are the platform's own demonstration, and three of them are registered by the
composition root: `Re.Sample.Mods` is an ordinary plugin, `Re.Sample.Managed` owns its bytes and can
therefore be reconciled, `Re.Sample.Foreign` is the inconvenient one whose payload belongs to a store
behind DRM and which honestly claims no `reconcilable`. `Re.Sample.Backup` is the cross-ecosystem
payoff: it names no game and serves both of the others (`Re.Host.Tests/CrossEcosystemPayoffTests`).

Dependency rule: **SDK never references the app. App references SDK** — in development by
project-ref at `../../../launcher-core/src/...` (relative to `src/<proj>/`), on publish by nupkg.
`Re.Cli.App` uses app-local in-memory services (namespace `Re.Cli.App.InMemory`), never `Re.Testing`
— that package is the plugin-conformance host, not a production dependency. App tests (`Re.Host.Tests`,
`Re.Cli.Tests`) test the real `PluginHost` via direct fixtures and take `InMemory*` from the SDK by
project-ref.

## Build and test

- `./gate.sh` — the single authority on whether the repository is green: the SDK's gate first
  (`../launcher-core/gate.sh`), then this build with warnings as errors, both suites including the
  out-of-process crash harness, and the skip count against its recorded baseline in both directions.
  Run it before every commit that touches code. `./gate.sh --app-only` skips the SDK when the SDK is
  known green and only app code changed.
- `dotnet build` — must be 0 warning / 0 error (TreatWarningsAsErrors).
- `dotnet test` — no regressions; approval tests must not turn red without an ABI change.
- Working directory for commands: `/home/hoshi/Projects/ReLauncherEx/launcher/`.

## Git: semantic commits

Each state change is a **separate logical commit**. Commit after every meaningful action; do not
accumulate. Format:

```
<type>(<scope>): <short imperative description>
```

- `type`: `feat` (new capability), `fix` (correction), `refactor` (no behavior change),
  `test` (tests only), `docs` (docs/comments only), `chore` (infrastructure, config, ci),
  `build` (build system).
- `scope`: project or subsystem — `abi`, `host`, `cli`, `testing`, `contracts.games`,
  `approval`, `repo`.
- Body (optional, only when it adds context): resolution, gate, reason. No filler.
- Description = imperative, single, concrete. NOT "fixed some thing SomeComponent...", "tweaked
  blah". State what changed: `fix(abi): drop game word from public surface`.

Examples:

```
feat(cli): add rl game select with --game context resolution
fix(approval): structural domain match instead of text regex
test(host): cover Cardinality.One AllHonored conflict
chore(repo): add AGENTS conventions and gitignore
refactor(store): rename schemaVersion param to version
```

Rules:
- One commit = one logical change. Related edits merge only when inseparable (one does not
  compile without the other).
- Do not accumulate uncommitted working debris; either commit or leave it alone.
- Clean history; no "wip", "fix test", "oops" — decide and commit once.
- Main branch `master`. Feature/slice work on short kebab-case branches (`feat/cli-dispatcher`),
  merged to `master` after green gates.

## Hard boundaries

- **`Re.Abi` public surface is locked by checks** (approval + budget ≤45 + domain-grep). No public
  API change without a deliberate decision; dispatcher/internals are internal Re.Host API.
- **Contract packages**: interfaces/records/static points only, zero implementation (§12.3).
- **`Re.Host` is invisible to plugins** (hard-lint §3). A plugin references only contract packages.
- Wire-first: immutable positional records, no setters, CancellationToken in async.
- **`Re.Cli` and `Re.Cli.UiKit` are packable, and Respect.CommandLine arrives through three
  `ProjectReference`s into `../../Respect.CommandLine`.** A project reference across repositories
  does not survive packing, so before publishing each must become a `PackageReference` with a
  matching entry in `Directory.Packages.props` — same treatment the launcher-core references get.

## Project docs

Two documents in `docs/`, both brief and both versioned with the code:

- `docs/canon.md` — the operative canon: the ten invariants with the location of each proof, the
  success signs this repo enforces, and dated amendments where a measurement corrected the corpus.
  An invariant is never deleted to make the suite green.
- `docs/known-gaps.md` — what the repo deliberately does not do, with the price of closing each. A
  new deliberate omission goes here in the same commit that makes it; a gap recorded is a decision,
  a gap discovered later was a lie by omission.

The slice narrative is the git history, not a file. What survives a slice is a canon amendment, a
gap entry, or a test — nothing needs a third place to live.

**Repository content is English.** Docs, comments, commit messages, test names: no Cyrillic
anywhere in a tracked file.