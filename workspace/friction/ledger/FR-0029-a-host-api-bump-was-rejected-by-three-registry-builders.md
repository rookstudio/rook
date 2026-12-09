# FR-0029: A host API bump was rejected by three registry builders

- **Status:** fixed
- **Severity:** p1
- **Area:** tooling/contracts
- **Found:** 2026-12-10
- **Fixed:** 2026-12-10
- **Guard:** gate: rook-games/gate.sh
- **Guard:** check: rook/workspace/check-state.sh
- **Source:** no public issue

## Symptom

After `ModuleContract.Version` moved from 2 to 3 and every game manifest moved to
`"minHostApi": 3`, the full games gate built and tested every suite, then failed while regenerating
the first child registry:

```text
registries/drg/modules/drg.json: minHostApi must be an integer between 1 and 2
```

The registry builder had its own copy of the host-API range. A contract bump that was already
approved by the launcher gate and the assembly ABI check was still rejected by a packaging script
after most of the work had run.

## Cause

`scripts/build-registry.py` validates `minHostApi` with a literal upper bound (`minimum > 2`). The
builder is copied into `rook-games`, `rook-modules` and `rook-registry`, so the same stale limit
existed three times. The copies are byte-compared by the games gate, but nothing tied the numeric
limit to `ModuleContract.Version`.

## Resolution

All three builders accept `1..3` and remain byte-identical. The games gate regenerates each child
registry, so the next bump fails immediately at packaging rather than after a release build. The
launcher gate's contract fingerprint and the SDK consumer check already cover the assembly side.

## Prevention

`rook-games/gate.sh` packages every game and its registry, and compares the builder copies with
`cmp`. `rook/workspace/check-state.sh` keeps the managed-repository shape. The next host-API change
must update the builder bound in the same change as `ModuleContract.Version`; the repeated copies
are a deliberate cross-repository check, not an invitation to edit one.
