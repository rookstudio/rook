# FR-0029: A host API bump was rejected by three registry builders
- **Status:** fixed · **Severity:** p1 · **Area:** tooling/contracts · **Found:** 2026-12-10 · **Fixed:** 2026-12-10
- **Guard:** gate: rook-games/gate.sh
- **Guard:** check: rook/workspace/check-state.sh
- **Source:** no public issue
- **Symptom:** After `ModuleContract.Version` moved from 2 to 3 and every game manifest moved to `"minHostApi": 3`, the full games gate built and tested every suite, then failed while regenerating the first child registry:
- **Cause:** `scripts/build-registry.py` validates `minHostApi` with a literal upper bound (`minimum > 2`). The builder is copied into `rook-games`, `rook-modules` and `rook-registry`, so the same stale limit existed three times.
- **Resolution:** All three builders accept `1..3` and remain byte-identical. The games gate regenerates each child registry, so the next bump fails immediately at packaging rather than after a release build.
- **Prevention:** `rook-games/gate.sh` packages every game and its registry, and compares the builder copies with `cmp`. `rook/workspace/check-state.sh` keeps the managed-repository shape.
