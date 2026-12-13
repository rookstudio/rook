# Contributing to Rook

Thanks for wanting to help. This repository is the **app** half of Rook: the broker,
the kernel, the CLI surface, the `rl` executable. The SDK half (`Re.Abi`, the contract
packages, the conformance host) lives in the sibling `rook-core` repository — a PR here
must never be needed to unblock a plugin author, and a PR there must never reference anything
here.

Rook is in active development. The workspace contract mode is `stabilizing`, so public surfaces
may change with a recorded decision; a green gate is not a production-readiness claim. Read
[`STATUS.md`](STATUS.md) before treating a release version as a long-term stability promise.

## Getting set up

```bash
git clone <this repository> rook
cd rook
```

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0); `global.json`
pins `10.0.100` with `rollForward: latestFeature`. The repository is net10.0-only — that is
deliberate, not an oversight; please do not send multi-targeting PRs.

The app build uses two source dependencies; the game and module builds add ReLib:

- **Rook Core** provides `Re.Abi`, the contract packages and conformance tools at
  `../rook-core`;
- **Respect.CommandLine** provides parsing, routing, help and completion through `RespectRoot`
  ([repository](https://github.com/Hoxiee/Respect.CommandLine)); the default is
  `../../Respect.CommandLine`, override it per machine;
- **ReLib** provides Minecraft metadata resolution and launch assembly through `ReLibRoot`; the
  default is `../libs/ReLib` for the game and module builds.

`Directory.Build.props` defines the local defaults and the per-machine overrides. CI checks out
current `main` of Rook Core, games, modules and ReLib: the train tests the code that will merge,
not a pin that stopped moving. The exact commit and dirty state are recorded in
`artifacts/BUILD-STAMP`; the nightly `workspace train` runs every managed repository gate against the same
`main`. Cross-repository state and downstream builds are in the required `workspace` check.

## The gate

`./gate.sh` is the single authority on green, and CI runs exactly it. It first gates the SDK
(`../rook-core/gate.sh`; use `--app-only` to skip while iterating on the app alone), then:

- builds with `TreatWarningsAsErrors` — there is no such thing as a warning here, and
  `CS1591` (missing XML docs on a public member) is a build error for packable projects;
- runs every hermetic suite, including the kernel crash harness and the module/acceptance suites;
- checks the **skip count** against a recorded baseline, in both directions: a new skip means
  an invariant was parked without a decision, and a vanished one means a parked invariant was
  deleted rather than kept — the one edit the invariant files forbid;
- compares each assembly's passed+skipped total with `tests/test-baseline.txt`, so deleting tests
  to make a red suite green cannot pass silently; regenerate the file with
  `scripts/update-test-baseline.sh` and commit it on its own;
- publishes the self-contained, single-file Linux x86-64 `rl` and starts it without a system
  .NET runtime, including a native SQLite journal open;
- checks repository content is English (no Cyrillic in any tracked file).

Run the gate before every commit that touches code. Changing the skip baseline is its own
commit with its own reason.

The module contract baseline (`tests/Re.Module.Sdk.Tests/PublicApi.Re.Module.Contracts.txt`) is
recorded in `contracts.lock.json`. Regenerating the baseline with `RL_UPDATE_SDK_API_BASELINE=1`
is not enough: the gate verifies the lock hash and refuses to run with the variable set. Record the
change with `scripts/contracts.sh update Re.Module.Contracts --reason "..."`, and add an ADR when
the surface change is a decision. `ModuleContract.Version` in
`src/Re.Module.Contracts/ModuleContracts.cs` is checked against the workspace manifest and every
module's `minHostApi` by the conductor.

## Invariants, gaps, and ADRs

The eleven kernel invariants (`docs/app-invariants.md`, "Kernel invariants": 1–10 plus 8b) are enforced by
tests, not by review. An invariant is **never deleted to make the suite green**: it turns green
when the mechanism arrives, or is rewritten because the invariant was wrong — which needs a canon
change first and a dated amendment.

What this repository does **not** do, on purpose, is recorded in `docs/known-gaps.md`; a
recorded gap is a decision. When you close one, remove the entry in the same commit and
update the skip baseline only if a skip turned green on its own.

## Conventions

- **Repository content is English.** Docs, comments, commit messages, test names: no Cyrillic
  in any tracked file. The gate greps for it, mechanically.
- Immutable positional records, no setters, `CancellationToken` in async signatures.
- Product plugin code stays surface-agnostic: samples and plugin-facing contracts do not
  reference `Re.Host`, `Re.Cli` or GUI types, and the hard-lint test enforces that shape. The known
  exception is `Re.Module.Minecraft`, which references `Re.Cli.UiKit`; do not copy it. `Re.Product`
  no longer references `Re.Cli.UiKit` and uses Spectre directly. The external SDK package bundles
  `Re.Host`/`Re.Kernel` for trusted module authors who need host workflows; that is an opt-in
  module surface, not a product-plugin dependency.
- One commit = one logical change, `type(scope): imperative description` (see `AGENTS.md` for
  the full convention). No "wip", no "fix test".
- Main branch is `main`; slice work on short kebab-case branches, merged after a green gate.

## Contributions at this stage

Rook is undergoing rapid architectural development. The most valuable contributions right now are
reproducible bug reports, compatibility testing, documentation fixes and reports of real-world
integration failures.

| Kind of contribution | Current policy |
|---|---|
| Bug reports | Welcome. |
| Testing games and platforms | Welcome. |
| Documentation fixes | Welcome. |
| Small bug fixes | Welcome; open an issue first if the fix crosses a contract. |
| New official game modules | Discuss before implementing; a compiled module is only for behavior the shared family cannot express. |
| Public API or contract changes | Discuss first; a change updates the baseline and lock with a reason, and a decision needs an ADR. |
| Large architectural pull requests | Discuss first. |

External module development is possible, but the SDK is not yet stable enough to provide
compatibility or maintenance guarantees. See [`STATUS.md`](STATUS.md).

## Reporting problems

Bugs and proposals as issues. Security vulnerabilities privately — see
[SECURITY.md](SECURITY.md), and please do not open a public issue for them.
