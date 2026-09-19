# Contributing to launcher

Thanks for wanting to help. This repository is the **app** half of ReLauncherEx: the broker,
the kernel, the CLI surface, the `rl` executable. The SDK half (`Re.Abi`, the contract
packages, the conformance host) lives in the sibling `launcher-core` repository — a PR here
must never be needed to unblock a plugin author, and a PR there must never reference anything
here.

## Getting set up

```bash
git clone <this repository> launcher
cd launcher
```

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0); `global.json`
pins `10.0.100` with `rollForward: latestFeature`. The repository is net10.0-only — that is
deliberate, not an oversight; please do not send multi-targeting PRs.

Three source dependencies live beside this repository:

- **ReLauncherEx.Core** provides `Re.Abi`, the contract packages and conformance tools at
  `../launcher-core`;
- **Respect.CommandLine** provides parsing, routing, help and completion through `RespectRoot`;
- **ReLib** provides Minecraft metadata resolution and launch assembly through `ReLibRoot`.

`Directory.Build.props` defines the local defaults and the per-machine overrides. CI is intended to
check out exact tested revisions; the launcher-core and ReLib placeholders in
`.github/workflows/ci.yml` must be replaced by published commit SHAs before a remote run is
reproducible. Moving branches are not an acceptable substitute.

## The gate

`./gate.sh` is the single authority on green, and CI runs exactly it. It first gates the SDK
(`../launcher-core/gate.sh`; use `--app-only` to skip while iterating on the app alone), then:

- builds with `TreatWarningsAsErrors` — there is no such thing as a warning here, and
  `CS1591` (missing XML docs on a public member) is a build error for packable projects;
- runs every hermetic suite, including the kernel's crash-harness and vertical acceptance tests;
- checks the **skip count** against a recorded baseline, in both directions: a new skip means
  an invariant was parked without a decision, and a vanished one means a parked invariant was
  deleted rather than kept — the one edit the invariant files forbid;
- publishes the self-contained, single-file Linux x86-64 `rl` and starts it without a system
  .NET runtime, including a native SQLite journal open;
- checks repository content is English (no Cyrillic in any tracked file).

Run the gate before every commit that touches code. Changing the skip baseline is its own
commit with its own reason.

## Invariants, gaps, and ADRs

The ten kernel invariants (`docs/canon.md` §7.1) are enforced by tests, not by review. An
invariant is **never deleted to make the suite green**: it turns green when the mechanism
arrives, or is rewritten because the invariant was wrong — which needs a canon change first
and a dated amendment.

What this repository does **not** do, on purpose, is recorded in `docs/known-gaps.md`; a
recorded gap is a decision. When you close one, remove the entry in the same commit and
update the skip baseline only if a skip turned green on its own.

## Conventions

- **Repository content is English.** Docs, comments, commit messages, test names: no Cyrillic
  in any tracked file. The gate greps for it, mechanically.
- Immutable positional records, no setters, `CancellationToken` in async signatures.
- `Re.Host` is invisible to plugins: a plugin references only contract packages plus
  `Re.Cli.UiKit`, and the hard-lint test enforces the shape. Do not add a `Re.Host` reference
  to a sample or a plugin.
- One commit = one logical change, `type(scope): imperative description` (see `AGENTS.md` for
  the full convention). No "wip", no "fix test".
- Main branch is `master`; slice work on short kebab-case branches, merged after a green gate.

## Reporting problems

Bugs and proposals as issues. Security vulnerabilities privately — see
[SECURITY.md](SECURITY.md), and please do not open a public issue for them.
