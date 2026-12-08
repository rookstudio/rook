# Friction register

A necrology of failure modes. One record per friction that cost real work: a missing seam, a
workaround that became a second implementation, a test harness that told a different truth, an
upstream contract with no specification, or a bug that escaped every guard.

The framing is deliberate: an entry is an obituary for a class of failure, not a complaint. Each
closed entry names the guard that now prevents recurrence; open entries name the next step;
accepted entries name the decision and its exit condition.

This is an engineering postmortem register, not an audit or incident log. Impact and affected
versions appear in the entries and linked reports where known.

Entries are living records: a guard may move, and a factual correction is recorded in the entry.
Git is the history.

## Platform generations

The dated shifts behind the register — game-free base, contract-1 baseline, contract-2 module era,
durable host, data-driven packs — are in
[reports/platform-generations.md](reports/platform-generations.md).

## An entry

One file per friction in `ledger/`, named `FR-NNNN-slug.md`. The header is flat Markdown; the
checker needs no YAML. A closed entry is accepted only with a guard that exists in the workspace.

```markdown
# FR-XXXX: The host could not load a module built against its own SDK

- **Status:** fixed
- **Severity:** p0
- **Area:** module/packaging
- **Found:** 2026-12-08
- **Fixed:** 2026-12-08
- **Guard:** gate: rook/scripts/check-module-template.sh
- **Commit:** rook@a7b5f13
- **Source:** gate failure in the 2026-12-08 module pass

## Symptom

...

## Cause

...

## Resolution

...

## Prevention

...
```

- `Status`: `fixed`, `open` or `accepted`.
- `Severity`: `p0` (blocks the product or risks data), `p1` (forces a workaround or a platform
  layer), `p2` (ergonomics).
- `Area`: a root (`launcher`, `contracts`, `sdk`, `module`, `game`, `conductor`, `upstream`,
  `tooling`, `docs`) with an optional leaf, for example `sdk/launch`.
- Fixed: `Fixed`, at least one `Guard`, and `Resolution` + `Prevention`.
- Open: `Next`. Accepted: `Decision`; it may name a guard for the behavior that replaced the
  friction.
- `Guard`: `test|gate|contract|adr|check: <workspace path>`; the path must exist. The check proves
  the path exists, not that the assertions are red-first; the entry states the mechanism and a
  reviewer verifies the assertion.
- `Commit`: optional `<repository>@<sha>` evidence, repeatable.
- `Source`: a backticked path or URL, or the words `no public issue`; a bare label is rejected.

`Prevention` explains the mechanism, not the intention. "Be careful" is not a guard.

The `workspace` job checks out sibling `main`, so a guard that exists only in an open sibling pull
request is not yet a guard: land the guard first, then record the entry that points at it.

## Reading paths

An external reviewer, five minutes: the summary at the top of `INDEX.md`, the three open entries,
the accepted decision, then `FR-0008` end to end and the shared guards.

An AI code-review agent: read the entry contract above, run `friction.py check`, filter entries by
the areas touched in the diff, and for each relevant entry open the guard and confirm it would fail
if the friction returned. Record a new workaround only with a guard that can land first.

## Commands

```bash
# scaffold the next entry
rook/workspace/friction/friction.py new --title "..." --severity p1 --area sdk/launch

# regenerate INDEX.md after editing entries
rook/workspace/friction/friction.py render

# schema, guard paths, dates and index freshness
rook/workspace/friction/friction.py check
```

`check` runs in `rook/workspace/verify.sh`, in the required `workspace` CI job, and in the
pre-commit and pre-push hooks. It fails on a missing guard path, a stale index, an incomplete
template, or a fixed entry without a guard.

Reports longer than an entry live in `reports/`; the entries cite them instead of repeating them.
