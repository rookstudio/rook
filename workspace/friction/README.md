# Friction register

A necrology of failure modes: one record per friction that cost real work, with the guard that
prevents recurrence. Fixed entries carry evidence; accepted entries name the decision and exit
condition; open entries name the next step. This is an engineering postmortem register, not an
audit or incident log. Git is the history.

## Platform generations

The dated shifts behind the register — game-free base, contract-1 baseline, contract-2 module era,
durable host, data-driven packs — are in
[reports/platform-generations.md](reports/platform-generations.md).

## An entry

One file per friction in `ledger/`, named `FR-NNNN-slug.md`. Entries are flat Markdown: metadata
and body sections are bold list fields. Several fields may share one line separated by ` · `;
`Guard` and `Commit` repeat on their own lines. Bodies stay terse — one or two sentences per
section. Longer narrative belongs in `reports/`.

```markdown
# FR-XXXX: The host could not load a module built against its own SDK
- **Status:** fixed · **Severity:** p0 · **Area:** module/packaging · **Found:** 2026-12-08 · **Fixed:** 2026-12-08
- **Guard:** gate: rook/scripts/check-module-template.sh
- **Commit:** rook@a7b5f13
- **Source:** `reports/hytale-integration-2026-12-04.md` §3.4
- **Symptom:** One or two sentences.
- **Cause:** One or two sentences.
- **Resolution:** One or two sentences.
- **Prevention:** One or two sentences.
```

Classic `## Section` headings are still accepted when a section needs paragraphs.

- `Status`: `fixed`, `open` or `accepted`.
- `Severity`: `p0` (blocks the product or risks data), `p1` (forces a workaround or a platform
  layer), `p2` (ergonomics).
- `Area`: a root (`launcher`, `contracts`, `sdk`, `module`, `game`, `conductor`, `upstream`,
  `tooling`, `docs`) with an optional leaf, for example `sdk/launch`.
- `Found` / `Fixed`: `YYYY-MM-DD`; `Fixed` is required only on fixed entries.
- `Guard`: `test|gate|contract|adr|check: <workspace path>`, repeatable; the path must exist. The
  check proves the path exists, not that the assertion is red-first; a reviewer confirms the
  mechanism. Land a guard before recording the entry that points at it.
- `Commit`: optional `<repository>@<sha>` evidence, repeatable.
- `Source`: a backticked path or URL, or the words `no public issue`; a bare label is rejected.
- Fixed entries need `Symptom`, `Cause`, `Resolution`, `Prevention` and at least one `Guard`.
  Open entries need `Symptom`, `Cause`, `Next`. Accepted entries need `Symptom`, `Cause`,
  `Decision`; an optional `Prevention` explains the guard mechanism.

## Reading paths

An external reviewer, five minutes: the summary at the top of `INDEX.md`, the accepted decisions,
the fixed entries for the areas they care about, then one entry end to end and its guards.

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

Reports in `reports/` are short summaries; entries cite them instead of repeating them.
