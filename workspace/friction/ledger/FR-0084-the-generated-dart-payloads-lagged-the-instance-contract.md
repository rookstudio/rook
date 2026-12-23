# FR-0084: The generated Dart payloads lagged the instance contract
- **Status:** fixed · **Severity:** p2 · **Area:** sdk/presentation · **Found:** 2026-12-12 · **Fixed:** 2026-12-12
- **Guard:** check: rook/scripts/check-architecture.sh
- **Commit:** rook@434f05a
- **Source:** `rook/docs/gui-contract.md`
- **Symptom:** The GUI payload check failed after the instance activity and metadata contract changed. The generated desktop models and schema no longer matched the payload roots emitted by the C# contract.
- **Cause:** The application contract gained fields and a new payload root, but the generated artifacts were not regenerated in the same change. The C# tests exercised the contract; nothing in them compared the generated desktop surface.
- **Resolution:** Commit `434f05a` regenerated the payloads from the contract: **76 payload roots** and **137 models**. The legacy desktop shell, its generator and both generated files were removed in the desktop cutover…
- **Prevention:** `rook/scripts/check-architecture.sh` now refuses a returning payload generator, generated schema, legacy desktop script or payload check in the repository. A contract change without a real payload declaration still fails the C# payload type tests before merge.
