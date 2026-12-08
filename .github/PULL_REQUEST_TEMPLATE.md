## Summary

What does this PR do, and why? Link the issue it closes, if any.

## Changes

- ...

## Invariant impact

- [ ] No invariant touched
- [ ] An invariant is now enforced by a test that turned green (mechanism arrived)
- [ ] An invariant was rewritten — the canon was changed first and carries a dated amendment
- [ ] A gap in `docs/known-gaps.md` was closed (entry removed in this PR)

## Friction

- [ ] No new friction: existing seams and guards covered this change
- [ ] Fixed friction recorded in `workspace/friction/ledger/FR-....md` with a guard
- [ ] Open friction recorded with the next step

## Testing

- [ ] `./gate.sh` is green (SDK first, then build, all hermetic suites, skip baseline)

## Notes

A skip count change is a separate commit with its own reason. A new skip needs a recorded
reason; a vanished one needs proof the mechanism arrived.
