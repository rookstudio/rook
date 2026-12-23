# FR-0036: Every module signature-v3 payload omitted afterOptional
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/release · **Found:** 2026-12-10 · **Fixed:** 2026-12-10
- **Guard:** check: rook/scripts/check-module-signing.sh
- **Source:** `rook/scripts/sign-module.sh`
- **Symptom:** A game module signed with the official module key failed `rl module verify` with `signature does not match the signed manifest payload`. The archive still installed under the permissive trust policy…
- **Cause:** The shell signer wrote ten declaration lines before the file list: schema version, kind, distribution, assembly, entry, execution, contract version, `after`, settings and capabilities.
- **Resolution:** `scripts/sign-module.sh` now writes the `afterOptional` line between `after` and the sorted settings. `scripts/check-module-signing.sh` signs a fixture with a throwaway P-256 key, rebuilds the canonical payload from the manifest, verifies the signature with `openssl`…
- **Prevention:** The gate now catches a canonical-payload drift before packaging or release. The signed `drg` and `recipes` archives verify with `rl module verify` and install as `signed`.
