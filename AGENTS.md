# ReLauncherEx launcher — development conventions

Rules for humans and agents working in `launcher/` (a git repository).

## Repo layout (sdk/app split)

Two repositories in `/home/hoshi/Projects/ReLauncherEx/`:
- `launcher/` (this) — the app: `Re.Host`, `Re.Cli.UiKit`, `Re.Cli`, `Re.Cli.App`. What a user downloads.
- `launcher-core/` — the SDK: `Re.Abi`, `Re.Contracts.Commands`, `Re.Contracts.Games`, `Re.Testing`
  (autonomous conformance stub-host). What a plugin author references.

Dependency rule: **SDK never references the app. App references SDK** — in development by
project-ref at `../../../launcher-core/src/...` (relative to `src/<proj>/`), on publish by nupkg.
`Re.Cli.App` uses app-local in-memory services (namespace `Re.Cli.App.InMemory`), never `Re.Testing`
— that package is the plugin-conformance host, not a production dependency. App tests (`Re.Host.Tests`,
`Re.Cli.Tests`) test the real `PluginHost` via direct fixtures and take `InMemory*` from the SDK by
project-ref.

## Build and test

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
- Main branch `main`. Feature/slice work on short kebab-case branches (`feat/cli-dispatcher`),
  merged to `main` after green gates.

## Hard boundaries

- **`Re.Abi` public surface is locked by checks** (approval + budget ≤45 + domain-grep). No public
  API change without a deliberate decision; dispatcher/internals are internal Re.Host API.
- **Contract packages**: interfaces/records/static points only, zero implementation (§12.3).
- **`Re.Host` is invisible to plugins** (hard-lint §3). A plugin references only contract packages.
- Wire-first: immutable positional records, no setters, CancellationToken in async.

## Workmap

Progress tracked in `docs/workmap/` — see `docs/workmap/WORKMAP.md`. Each slice/plan updates the
map: what is done, what is in progress, what is blocked and why. The map anchors the next session;
it is a reference, not a showcase.