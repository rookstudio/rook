# Workspace harness

Status: current · Owner: rook · Read next: [architecture.md](../docs/architecture.md)

The launcher is a multi-repository product; a green build in one checkout is meaningless if its
contract was replaced in another. This directory is the conductor: release train, verification and
merge blockers.

## Invariant

**`main` is always a compatible train.** Every repository's `main` builds against every other
repository's `main`, and every public contract on `main` matches its recorded lock. A red train
blocks the default branch; a release re-runs the tagged gate and treats a red train as a stop signal.

| Check | Proves |
|---|---|
| `gate` | Repository authority: build, tests, baselines, packaging, domain rules |
| `workspace` | State, frozen contracts, docs check, friction register and downstream consumer build; run by the conductor from `rook` `main`, not the PR |

Both run on `pull_request` and `merge_group`; nightly train covers `main`. The `main-protected`
ruleset (`workspace/rulesets/main.json`, applied by `workspace/apply-protection.sh`) requires both,
a pull request, linear history, merge queue, and forbids deletion/force pushes. All five managed
repositories carry `gate`/`workspace` jobs and `ref: main` pins; a missing job or moving/stale `ref:`
fails `workspace`.

## What runs where

| Command | Cost | When |
|---|---|---|
| `rook/workspace/verify.sh` | seconds | Before a green claim and in hooks |
| `rook/workspace/verify.sh --repo NAME --allow-dirty` | seconds | Local state for one repo while siblings are mid-edit; contracts/friction stay workspace-wide |
| `rook/workspace/verify.sh --changed` | seconds | State check for every managed repo with local work; contracts/friction stay workspace-wide |
| `rook/workspace/build-consumers.sh --changed NAME` | minutes | `workspace` CI job: builds every transitive consumer of the changed repo |
| `rook/workspace/train.sh` | tens of minutes | Nightly, before release, after conductor change: all managed gates |
| `rook/workspace/apply-protection.sh` | seconds | Once after workflows reporting `gate`/`workspace` are on `main` |

`workspace.json` is source of truth: managed repo paths/URLs/gates/solutions, `dependsOn` graph and
external source dependency (`ReLib`). Respect.CommandLine is a NuGet package pinned in
`rook/Directory.Packages.props`.

### Build lock

Cross-repo project references write the same sibling `obj/`/`bin/`. Gates and `build-consumers.sh`
re-exec through `with-build-lock.sh` (one workspace-scoped `flock` for the whole gate; nested gates
see `ROOK_BUILD_LOCK_HELD=1`). Direct `dotnet` calls must use the wrapper:

```bash
rook/workspace/with-build-lock.sh dotnet test path/to/tests.csproj
```

The lock is keyed by workspace root in `${TMPDIR:-/tmp}` and does not serialize separate
workspaces. The wrapper keeps the lock in its shell and closes the descriptor for children so a
compiler server cannot inherit it. Without `flock` it warns and runs unsynchronized.
`workspace/build-lock-test.sh` (in `verify.sh`) proves a command leaving a background child releases
the lock for immediate acquisition.

## Cross-repository pins

Sibling checkouts in workflows use `ref: main`; 40-character pins are rejected by `check-state.sh`
because a stuck pin hides the next incompatibility until release day. Tested commits are recorded:
`gate.sh` writes `artifacts/BUILD-STAMP` (launcher commit, `core_commit=`, `respect_version=`, dirty
state); `train.sh` records every gate commit in `rook/artifacts/workspace/train.json`.

`workspace` jobs check out only managed siblings; before building consumers the conductor runs
`checkout-externals.sh` to materialize `externalRepos` (`ReLib`) at the manifest ref, so pin refresh
is one `workspace.json` change. A `rook-core` workspace job names no external library; its own
gate checks out nothing outside its repo. Workflows that build an external consumer directly still
pin the checkout; `check-state.sh` allows those 40-character pins only for `externalRepos` and
requires agreement with the manifest.

An upstream PR builds current `main` of every consumer; a downstream PR builds current `main` of
its dependencies (checkout block). This closes stale-pin holes both ways. Two repos merging
incompatible changes in the same instant are caught by the nightly train, which blocks releases.

## Breaking cross-repository changes

An upstream removal cannot merge atomically with consumer updates: both sides are red until one
leads. Use:

1. Add the new surface alongside the old (additive, no break).
2. Merge upstream; migrate and merge consumers.
3. Remove the old surface later when no consumer references it.

A temporary compatibility shim is acceptable when named with a removal condition. Moving a sibling
pin to an old commit is not; `check-state.sh` rejects it because it hides this window.

## Friction register

[`friction/`](friction/) records failure modes costing real work: symptom, cause, resolution and the
guard preventing recurrence. Fixed entries name an existing guard; open entries name the next step;
accepted entries name the decision. `INDEX.md` is generated. `friction.py check` runs in `verify.sh`,
the required `workspace` job and hooks; schema/commands in [`friction/README.md`](friction/README.md).

## Frozen contracts

Public surfaces are recorded twice: the approval baseline the test compares against and
`contracts.lock.json` (SHA-256 + decision). Editing a baseline alone fails the gate because the lock
no longer matches. Locks live in `rook-core/contracts.lock.json` and `rook/contracts.lock.json`.

`workspace.json` sets `contractMode: stabilizing`; each lock records per-package state. Rook is
pre-release with no external users: break public/manifest contracts directly for a cleaner shape;
do not carry shims. Record every change:

```bash
UPDATE_API_APPROVALS=1 dotnet test tests/Re.Abi.ApprovalTests
scripts/contracts.sh update Re.Abi --reason "why the surface changed"
unset UPDATE_API_APPROVALS
./gate.sh
```

The gate refuses to run while `UPDATE_API_APPROVALS` or `RL_UPDATE_SDK_API_BASELINE` is set, so an
inherited variable cannot rewrite evidence. The `workspace` job requires the lock diff in the same
PR; approval-only change is red.

When stabilizing, freeze every lock in two phases (repos merge separately):

```bash
rook/workspace/freeze-contracts.sh --confirm \
  --adr rook-core=docs/adr/0010-contract-freeze.md \
  --adr rook=docs/adr/0001-module-contract-freeze.md
rook/workspace/freeze-contracts.sh --promote --confirm
```

After promotion, a public-surface change needs: a new ADR in the same repo/PR; a higher contract
version; `ROOK_CONTRACT_CHANGE=1` when updating the lock; `workspace` verifying the ADR exists, is
in the diff and the version rose. No unfreeze command; reopening is an incident.

## Changing the conductor

`check-state.sh` asserts every `ci.yml` has `gate`/`workspace` jobs and a `merge_group` trigger;
removing any turns every repo's `workspace` job red. A conductor change therefore needs a `rook` PR
first, then consumers adopt the shape. A repo's `gate.sh` can be weakened by a PR, but the conductor
verifies state/contract locks/host-version alignment/consumer build independently from `rook`.
`rook` is the conductor root of trust; protect it with the ruleset and review harness changes as
infrastructure.

## Local hooks

```bash
rook/workspace/install-hooks.sh
rook/workspace/install-hooks.sh --uninstall
```

Hooks refuse direct `main` pushes (`ROOK_ALLOW_MAIN_PUSH=1` overrides), Cyrillic content, generated
output, contract drift and non-conventional commit subjects. They are a convenience (`--no-verify`
bypasses); CI runs the same checks without an escape hatch.

## Rollout order

1. Merge the conductor in `rook` first (owns action, contract lock, workflows).
2. Merge `rook-core`, then games/modules/registry with the same two jobs and `ref: main` pins. `ReLib` is independent and untouched.
3. Confirm a PR reports both checks and a deliberate break turns each red.
4. Confirm every managed repo's `workspace` job is green.
5. Run `rook/workspace/apply-protection.sh` (creates/updates the same ruleset everywhere).
6. Run the nightly train via `workflow_dispatch`; close the red-train issue only after a real green run.

Do not apply the ruleset before new workflows are on `main`: required checks no workflow reports
block every PR.

## Limits

- A repository administrator can edit/bypass rulesets. GitHub permissions are the root; the harness makes the normal path mechanical, not the malicious admin impossible.
- The workspace is not atomic: two repos can merge incompatible commits simultaneously; the nightly train catches it and blocks releases; the merge queue shortens the window.
- `workspace` builds consumers but does not run their tests; each gate does. The nightly train runs the full set.
- The contract lock proves the approved file matches the recorded decision; it does not regenerate the API. Rewriting an approval test in the same PR is still a reviewed contract change. The lock removes drift, not the need for review.
