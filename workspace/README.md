# Workspace harness

Status: current · Owner: rook · Read next: [architecture.md](../docs/architecture.md)

The launcher is a multi-repository product. A green build in one checkout is meaningless if the
contract it compiled against was already replaced in another. This directory is the conductor: the
single place that defines the release train, verifies it and turns its rules into merge blockers.

## The invariant

**`main` is always a compatible train.** Every repository's `main` builds against every other
repository's `main`, and every public contract on `main` matches its recorded lock. A red train is
not a flaky advisory; it blocks the default branch. A release re-runs the tagged gate and treats a
red train as a stop signal.

Two required checks enforce it in every managed repository:

| Check | What it proves |
|---|---|
| `gate` | The repository's own authority: build, tests, baselines, packaging and its domain rules. |
| `workspace` | State, frozen contracts, the docs check, the friction register and the downstream consumer build, run by the conductor from `rook` `main`, not from the pull request under test. |

Both run on `pull_request` and `merge_group`; the nightly train covers `main` after the queue. The
`main-protected` ruleset
requires them, requires a pull request, linear history and a merge queue, and forbids deletion and
force pushes. The ruleset is code: `workspace/rulesets/main.json`, applied by
`workspace/apply-protection.sh`.

All five managed repositories carry the `gate` and `workspace` jobs and `ref: main` pins; the
conductor checks that shape unconditionally. A repository without either job, or with a moving or
stale `ref:`, fails `workspace`.

## What runs where

| Command | Cost | When |
|---|---|---|
| `rook/workspace/verify.sh` | seconds | Before a green claim and in pre-commit/pre-push hooks. |
| `rook/workspace/verify.sh --repo NAME --allow-dirty` | seconds | Local state check for one repository while siblings are mid-edit; contracts and friction stay workspace-wide. |
| `rook/workspace/verify.sh --changed` | seconds | State check for every managed repository with local work, so an unrelated dirty registry cannot turn a scoped claim red; contracts and friction stay workspace-wide. |
| `rook/workspace/build-consumers.sh --changed NAME` | minutes | The `workspace` CI job; builds every transitive consumer of the changed repository. |
| `rook/workspace/train.sh` | tens of minutes | Nightly, before a release, and after a conductor change. Runs every managed repository gate. |
| `rook/workspace/apply-protection.sh` | seconds | Once, after the workflows that report `gate`/`workspace` are on `main`. |

`workspace.json` is the source of truth: managed repository paths, URLs, gates, solutions, the
`dependsOn` graph used to build consumers, and the external source dependency (`ReLib`).
Respect.CommandLine is a NuGet package pinned in `rook/Directory.Packages.props`.

### Build lock

Project references cross repository boundaries, so two agents building in different checkouts still
write the same sibling `obj/`/`bin/` files. The repository gates and `build-consumers.sh` re-exec
through `with-build-lock.sh`, which holds one workspace-scoped `flock` for the whole gate. A nested
gate sees `ROOK_BUILD_LOCK_HELD=1` and does not take it twice. A direct `dotnet` call outside a gate
must use the wrapper explicitly:

```bash
rook/workspace/with-build-lock.sh dotnet test path/to/tests.csproj
```

The lock is keyed by the workspace root and lives in `${TMPDIR:-/tmp}`; it does not serialize two
separate workspaces. The wrapper keeps the lock in its own shell and closes the descriptor for the
child, so a long-lived compiler server cannot inherit the lock and keep it after the command exits.
Without `flock` the wrapper prints one warning and runs the command unsynchronized.
`workspace/build-lock-test.sh`, run by `verify.sh`, locks a command that leaves a background child
and then requires the same lock to be immediately acquirable.

## Cross-repository pins

Sibling checkouts in workflows use `ref: main`. A 40-character pin is rejected by
`check-state.sh`, because a pin that stops moving hides the next incompatibility until release day.
The commit actually tested is not lost: `gate.sh` writes `artifacts/BUILD-STAMP` with the launcher
commit, `core_commit=`, `respect_version=` and dirty state, and the full train records every gate
commit in `rook/artifacts/workspace/train.json`.

`workspace` jobs only check out managed siblings. Before building consumers, the conductor action
runs `checkout-externals.sh` to materialize every `externalRepos` entry (`ReLib`) at the manifest
ref, so a pin refresh lives in `workspace.json` alone instead of one commit per repository.
A `rook-core` workspace job therefore names no external library, and core's own `gate` job checks
out nothing outside its repository. Workflows that build an external consumer directly still pin
the checkout; `check-state.sh` allows those 40-character pins only for `externalRepos` entries and
requires them to agree with the manifest.

A pull request in an upstream repository is built against the current `main` of every consumer
(`build-consumers.sh`). A pull request in a downstream repository is built against the current
`main` of its dependencies (the checkout block in its `workspace` job). Together they close the
stale-pin hole in both directions. The remaining race — two repositories merging incompatible
changes in the same instant — is caught by the nightly train, which is why it blocks releases.

## Breaking cross-repository changes

A change that removes or reshapes an upstream surface cannot merge atomically with the consumer
updates it needs: the upstream pull request builds current consumer `main`, and the consumer pull
request builds current upstream `main`. Both are red until one side leads. The conductor does not
hide that; it refuses to pretend the train is green. Use the ordinary sequence:

1. Add the new surface alongside the old one (additive, no consumer break).
2. Merge the upstream change; migrate and merge consumers.
3. Remove the old surface in a later upstream change, when no consumer references it.

A temporary compatibility shim is acceptable when it is named and has a removal condition. Moving
a sibling pin to the old commit is not: `check-state.sh` rejects it precisely because it hides this
window.

## Friction register

[`friction/`](friction/) records failure modes that cost real work: symptom, cause, resolution and
the guard that now prevents recurrence. A fixed entry needs a guard that exists in the workspace;
open entries name the next step; accepted entries name the decision. `INDEX.md` is generated.

`friction.py check` runs in `verify.sh`, the required `workspace` job and the hooks. The schema and
commands are in [`friction/README.md`](friction/README.md).

## Performance roadmap

[`performance-roadmap.md`](performance-roadmap.md) is the working TODO register for measured
performance findings and improvement proposals. It keeps problem confidence and solution confidence
separate; measured behavior remains in [`../docs/performance.md`](../docs/performance.md).

## CLI, GUI and static-surface roadmap

[`cli-gui-roadmap.md`](cli-gui-roadmap.md) is the working register for CLI cleanup, the neutral
Respect extensions, the application/GUI API, the Avalonia desktop, and the static command/catalog
projection. It also carries the deletion register and phase gates.

Session checkpoint (paused 2026-12-17): [`cli-gui-checkpoint.md`](cli-gui-checkpoint.md).

[`cli-gui-cutover-plan.md`](cli-gui-cutover-plan.md) is the deletion-first execution plan that
supersedes the incremental phase ordering where they differ: target architecture, assembly
ownership, ordered slices, delete list, freeze list and the first parallel wave.

## Frozen contracts

Public surfaces are recorded twice: the approval baseline that the test compares against, and
`contracts.lock.json`, which records a SHA-256 and a decision. Editing a baseline alone fails the
gate because the lock no longer matches. The lock lives in the owning repository:
`rook-core/contracts.lock.json` and `rook/contracts.lock.json`.

### Stabilizing mode (current)

`workspace.json` sets `contractMode: stabilizing`; each lock records a per-package state. Rook is
pre-release with no external users: break any public or manifest contract directly when a cleaner
shape is better; do not carry compatibility shims. Every change is recorded:

```bash
# 1. regenerate the approval baseline deliberately
UPDATE_API_APPROVALS=1 dotnet test tests/Re.Abi.ApprovalTests

# 2. record the decision and the new fingerprint
scripts/contracts.sh update Re.Abi --reason "why the surface changed"

# 3. unset the update variable, then run the gate
unset UPDATE_API_APPROVALS
./gate.sh
```

The gate refuses to run while `UPDATE_API_APPROVALS` or `RL_UPDATE_SDK_API_BASELINE` is set, so an
inherited environment variable cannot rewrite the evidence it is checking. The `workspace` job also
requires the lock diff in the same pull request; an approval-only change is red.

### Frozen mode

When the platform stabilizes, freeze every lock in two phases. The repositories merge separately,
so the manifest cannot say frozen before every lock does.

```bash
# phase 1: flip every lock; commit each contracts.lock.json and its ADR, merge rook, then
# rook-core, then the rest
rook/workspace/freeze-contracts.sh --confirm \
  --adr rook-core=docs/adr/0010-contract-freeze.md \
  --adr rook=docs/adr/0001-module-contract-freeze.md

# phase 2: verify every lock is frozen, then set contractMode=frozen
rook/workspace/freeze-contracts.sh --promote --confirm
```

After promotion, a public-surface change requires all of:

1. a new ADR in the same repository, included in the same pull request;
2. a higher contract version in the lock;
3. an explicit `ROOK_CONTRACT_CHANGE=1` when updating the lock;
4. the `workspace` job verifying that the ADR exists, is part of the diff and the version rose.

There is no unfreeze command. Reopening a frozen surface is an incident, not a routine edit.

## Changing the conductor

`check-state.sh` itself asserts the shape of every `ci.yml`: a `gate` job named `gate`, a `workspace`
job named `workspace`, and a `merge_group` trigger. Removing any of them turns every managed repository's
`workspace` job red. A conductor change therefore needs a `rook` pull request first; only then can a
consumer repository adopt a different shape.

A repository's own `gate.sh` can still be weakened by a pull request, but it cannot weaken the
conductor check: state, contract locks, host-version alignment and the consumer build are verified
independently from the `rook` checkout. The launcher repository is the conductor's root of trust;
protect it with the ruleset and review its harness changes as infrastructure.

## Local hooks

```bash
rook/workspace/install-hooks.sh
# uninstall
rook/workspace/install-hooks.sh --uninstall
```

The hooks refuse direct `main` pushes (`ROOK_ALLOW_MAIN_PUSH=1` overrides), Cyrillic content,
generated output, contract drift and non-conventional commit subjects. They are a convenience:
they can be bypassed with `--no-verify`, and CI still runs the same checks without an escape hatch.

## Rollout order

1. Merge the conductor in `rook` first: it owns the action, the contract lock and the workflows.
2. Merge `rook-core` next: the conductor's lock exists by then. Then merge games, modules and
   the registry; each carries the same two jobs and `ref: main` pins. `ReLib` is an independent
   library and is not modified by this harness.
3. Confirm a pull request reports both `gate` and `workspace`, and that a deliberate break turns
   each one red.
4. Confirm every managed repository's `workspace` job is green.
5. Run `rook/workspace/apply-protection.sh`; it creates or updates the same ruleset in every
   repository.
6. Run the nightly train once from `workflow_dispatch` and close the red-train issue only after a
   real green run.

Do not apply the ruleset before the new workflows are on `main`: required checks that no workflow
reports block every pull request, which is the failure the harness exists to prevent.

## Limits

- A repository administrator can edit a ruleset or bypass a check. GitHub's permission model is the
  root; the harness makes the normal path mechanical, not the malicious administrator impossible.
- The workspace is not atomic: two repositories can merge incompatible commits at the same instant.
  The nightly train catches it and is the release backstop; the merge queue shortens the window.
- The `workspace` job builds consumers but does not run their tests; each repository's `gate` does.
  The nightly train runs the full set.
- The contract lock proves the approved file matches the recorded decision; it does not regenerate
  the API itself. Rewriting the approval test in the same pull request is still a deliberate,
  reviewed contract change, not an accidental one. The lock removes drift, not the need for review.
