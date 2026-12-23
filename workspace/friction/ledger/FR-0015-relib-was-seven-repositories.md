# FR-0015: Minecraft changes required seven coordinated pins
- **Status:** fixed · **Severity:** p2 · **Area:** tooling/relib · **Found:** 2026-12-05 · **Fixed:** 2026-12-05
- **Guard:** gate: libs/ReLib/.github/workflows/ci.yml
- **Commit:** ReLib@2688a5e
- **Source:** ReLib consolidation, 2026-12-05; `reports/platform-generations.md`
- **Symptom:** A Minecraft metadata, auth, mods or engine change spanned seven ReLib repositories. Every seam change needed coordinated pins in `rook-games` and `rook-modules`, and a fix could land while a consumer still built the older revision.
- **Cause:** The repository split mirrored the package split, not the release cadence. Packages that shipped together were versioned and pinned separately.
- **Resolution:** One `ReLib` repository composes all packages from one tree. CI and release run per package from the same commit, and consumers use one checkout instead of seven pins.
- **Prevention:** The ReLib CI workflow builds and tests the composed tree. The workspace manifest references one ReLib checkout, so a second source would be a reviewed manifest change rather than a silent pin.
