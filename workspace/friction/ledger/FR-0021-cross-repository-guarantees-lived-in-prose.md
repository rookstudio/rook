# FR-0021: The cross-repository guarantees lived in prose

- **Status:** fixed
- **Severity:** p1
- **Area:** conductor/contracts
- **Found:** 2026-12-07
- **Fixed:** 2026-12-08
- **Guard:** check: rook/workspace/verify.sh
- **Guard:** check: rook/workspace/check-state.sh
- **Commit:** rook@ea6e53f
- **Source:** workspace harness pass, 2026-12-08; no public issue

## Symptom

Frozen contracts were already violated, and sibling CI pinned 40-hex commits that stopped moving.
The rules existed in `AGENTS.md`, but nothing failed when a repository broke them. A green build in
one checkout could hide an incompatible sibling until release.

## Cause

A multi-repository product was verified one repository at a time. There was no code that owned the
train: repository state, locks and downstream consumers were prose.

## Resolution

`workspace.json` and the workspace conductor scripts — the multi-repository checks that verify
every checkout together — check state, contract locks, stale pins, CI shape and the downstream
consumer build. `main` is one compatible train; the required `workspace` check and the nightly
`train.sh` enforce it. Contract changes need a recorded decision, not a baseline edit.

## Prevention

`verify.sh` is the local floor, the `workspace` job is a merge blocker, and `train.sh` runs every
managed gate nightly. The conductor is code, so an exception needs a change to the checker.
