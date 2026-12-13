# Rook launcher — development conventions

## Repo layout (sdk/app split)

Repositories in the parent workspace:
- `rook/` (this) — the app: `Re.Host` (the meeting broker), `Re.Kernel` (journal, plan, realms,
  capability broker), `Re.Cli.UiKit`, `Re.Cli`, `Re.Cli.App` (the `rl` binary), `Re.Modules`
  (startup module contract), `Re.Product` (shared product contracts), six sample plugins under
  `samples/`, and the platform modules under `modules/`. Games are not part of this repository;
  official games live in `rook-games`, and the release gate must keep the base artifact game-free
  and smoke the base without games.
- `rook-core/` — the SDK: `Re.Abi`, `Re.Kernel.Contracts`, `Re.Contracts.Commands`,
  `Re.Contracts.Games`, `Re.Vocab.Core`, `Re.Testing` (conformance stub-host).
- `rook-registry/` — metadata-only official registry: module entries, canonical registry signing
  and package staging. It references launcher release artifacts and never ships launcher code.

Samples are fixtures, not shipping modules: `Re.Sample.Mods` is an ordinary plugin,
`Re.Sample.Managed` owns its bytes and is reconcilable, `Re.Sample.Foreign` claims no
`reconcilable` (payload behind DRM), and `Re.Sample.Backup` names no game and serves both
(`Re.Host.Tests/CrossEcosystemPayoffTests`).

Game modules are external packages discovered at startup from bundled and user roots. A module
owns its command root, product plugins, doctor probes and daemon operation kinds; the core
(`Re.Cli.App`, `Re.Cli`, `Re.Application`, `Re.Kernel`, `Re.Platform.Local`) must not reference a
game project, namespace or command. Adding a game is a package plus manifest, never a core edit.

Account modules are separate from games: `Re.Module.Accounts` owns the global `account` root,
offline identity, durable store and per-consumer bindings; Microsoft and Ely.by providers ship
separately from `rook-modules`. Games consume `Re.Accounts.IAccountDirectory` and
`IAccountSessionBroker` and must not reference a provider module or account type. The contract is
`src/Re.Accounts`, not a game module. See [`docs/accounts.md`](docs/accounts.md).

Modules are trusted startup code. Manifest signatures and digests are verified for admission, but
there is no sandbox; registration and product contributions run in-process, and an `isolated`
module only moves command handlers to a worker with the same OS permissions. A running daemon
swaps one collectible module generation for the next in-process; a one-shot process exits. A
malformed module declaration degrades that module and its commands, not the CLI: the loader
reports a diagnostic naming the module, and the rest of the surface stays usable.

Dependency rule: **SDK never references the app; the app references the SDK** — by project-ref
at `../../../rook-core/src/...` (relative to `src/<proj>/`) in development, by nupkg on publish.
`Re.Cli.App` uses app-local in-memory services (`Re.Cli.App.InMemory`), never `Re.Testing`. The
gated app tests are `Re.Host.Tests`, `Re.Cli.Tests`, `Re.Kernel.Tests`, `Re.Platform.Local.Tests`,
`Re.Sharing.Tests`, `Re.Steam.Tests`, `Re.Application.Tests`, `Re.Module.Sdk.Tests`,
`Re.Module.Testing.Tests`, `Re.Sample.Game.Tests` and `Re.Acceptance.Tests`.

## Build and test

- [`./gate.sh`](gate.sh) is the single authority on green; run it once, after the last edit, at the join.
  `--app-only` skips the SDK and is for iteration only; a push claim needs the full gate. The
  script header states what it checks; do not restate it here.
- `MSBUILDDISABLENODEREUSE=1` is set by the gate. Do not run full `dotnet build`/`dotnet test`
  concurrently in this tree, including from parallel agents: shared `obj/`/`bin/` and resident
  MSBuild nodes make every result untrustworthy.
- `dotnet build` — 0 warning / 0 error (`TreatWarningsAsErrors`). `dotnet test` — no regressions;
  approval tests must not turn red without an ABI change.
- Never hand-edit a test baseline or skip count. Regenerate with
  `scripts/update-test-baseline.sh` and commit it on its own, as the gate requires.
- A release artifact carries its source stamp (version and commit); a dirty tree must be visible
  in that stamp, not hidden. Never label an artifact a clean release from an uncommitted tree.
- Working directory: `rook/`.
- Install roots are separate: the CLI and bundled modules go to
  `${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli`, the desktop bundle to
  `.../rook/app`; neither owns the other's files. User modules stay in `.../rook/user-modules`.

## Git: semantic commits

One commit = one logical change; commit or leave working debris alone. Format:

```
<type>(<scope>): <short imperative description>
```

- `type`: `feat`, `fix`, `refactor` (no behavior change), `test`, `docs`, `chore`, `build`;
  `scope`: `abi`, `host`, `cli`, `testing`, `contracts.games`, `approval`, `repo`.
- Body only when it adds context: resolution, gate, reason.
- Description: imperative, single, concrete. No "wip", "fix test", "oops".
- Main branch `main`; feature work on short kebab-case branches, merged after green gates.

## Hard boundaries

- **`Re.Abi` public surface is locked by checks** (approved API file + domain-grep; no numeric
  type budget since `rook-core` ADR 0006). No public API change without a deliberate decision;
  dispatcher/internals are internal Re.Host API.
- **Contract packages**: interfaces/records/static points only, zero implementation (§12.3).
- **Product plugin code stays surface-agnostic** (hard-lint §3): samples and plugin-facing
  contracts do not reference `Re.Host`, `Re.Cli` or GUI types. The external SDK package bundles
  `Re.Host`/`Re.Kernel` for trusted module authors who need host workflows; that is an opt-in
  module surface, not a product-plugin dependency. The known exception is `Re.Module.Minecraft`,
  which references `Re.Cli.UiKit`; do not spread that pattern. `Re.Product` itself no longer
  references `Re.Cli.UiKit` and uses Spectre directly.
- Wire-first: immutable positional records, no setters, CancellationToken in async.
- **`Re.Cli` and `Re.Cli.UiKit` are not standalone packages; Respect.CommandLine arrives through
  three `ProjectReference`s into `../../Respect.CommandLine` and `Re.Cli` also references the
  non-packable `Re.Product`.** A cross-repository project reference does not survive packing:
  before publishing either one, replace the project references with matching `PackageReference`
  entries in `Directory.Packages.props`.

## Project docs

- `README.md`, `CONTRIBUTING.md`, `SECURITY.md` — the human-facing OSS front door; `AGENTS.md`
  stays the working rulebook.
- `docs/README.md` — the documentation router. Add every new document there in the same change.
- `docs/app-invariants.md` — the eleven invariants (1–10 plus 8b) with each proof's location and
  dated amendments. An invariant is never deleted to make the suite green.
- `docs/known-gaps.md` — what the repo deliberately does not do, with the price of closing
  each. A new deliberate omission goes here in the same commit that makes it.

Docs rules: one fact, one owner; link instead of copying; READMEs describe the present, history goes
to ADRs, release notes or `workspace/history/`; keep entry docs within the budgets in the root
`AGENTS.md`. `workspace/check-docs.py` runs in `verify.sh` and fails on broken links, unlisted docs,
missing ADR links, over-budget entry docs and release archaeology.

The slice narrative is git history, not a file: what survives a slice is a canon amendment, a
gap entry or a test.

**Repository content is English.** Docs, comments, commit messages, test names: no Cyrillic
anywhere in a tracked file.
