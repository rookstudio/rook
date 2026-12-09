# FR-0028: Checking one game required rebuilding every game

- **Status:** fixed
- **Severity:** p2
- **Area:** tooling/gates
- **Found:** 2026-12-10
- **Fixed:** 2026-12-10
- **Guard:** gate: rook-games/gate.sh
- **Guard:** check: rook/workspace/verify.sh
- **Source:** no public issue

## Symptom

While one game corner was changing, the only supported check was `rook-games/gate.sh`, which built
the whole solution, ran every game suite and packaged every game. In a multi-agent workspace that
turned one agent's in-progress game into another agent's red gate. The conductor had the same shape:
`check-state.sh` already accepted `--repo` and `--allow-dirty`, but `verify.sh` did not preserve
those flags, so a scoped local check failed on options meant for the state step.

The cost is not only time. A red full gate does not say whether the change under test is wrong or a
sibling tree is mid-edit, so the natural next move is to ignore the gate.

## Cause

The gate had one release-grade path and no scoped path. The conductor exposed flags only on its
inner script, while the documented entry point re-parsed arguments and dropped them.

## Resolution

`gate.sh --game <id>` finds that game's test project, runs it in Release, packages only that game
through `package-all.sh <id>`, and checks only that child registry. The full path is unchanged and
still the release gate. Both paths export `MSBUILDDISABLENODEREUSE=1` so a direct gate run does not
leave build nodes behind.

`verify.sh` now accepts `--repo`, `--allow-dirty` and `--ci` for `check-state.sh`, passes `--root`
to every conductor check, and rejects scoped flags with `--full`. Contracts and friction remain
workspace-wide; the help text says so rather than implying a scoped check is a release claim.

## Prevention

The scripts are the guard: `gate.sh --game hytale` is the scoped recipe, and
`verify.sh --repo rook --allow-dirty` is the local conductor recipe. The full gate still owns the
release claim. Report the exact command and result, and never call a scoped run green for the
workspace.
