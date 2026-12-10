# FR-0036: Every module signature-v3 payload omitted afterOptional

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/release
- **Found:** 2026-12-10
- **Fixed:** 2026-12-10
- **Guard:** check: rook/scripts/check-module-signing.sh
- **Source:** `rook/scripts/sign-module.sh`

## Symptom

A game module signed with the official module key failed `rl module verify` with
`signature does not match the signed manifest payload`. The archive still installed under the
permissive trust policy, so the failure only appeared when a signature was actually checked.

## Cause

The shell signer wrote ten declaration lines before the file list: schema version, kind,
distribution, assembly, entry, execution, contract version, `after`, settings and capabilities.
The C# verifier's canonical version-3 payload has eleven: it also writes the `afterOptional` line.
Signing and verification therefore hashed different bytes for every version-3 module, including
manifests where `afterOptional` was absent because the line itself is still part of the payload.

No test compared the shell signer's payload with the verifier's canonical text; the existing
signature tests exercised the C# builder only.

## Next

Do not let the shell signer and the C# verifier maintain separate payload formats. Test the
signer's exact bytes against the documented canonical form.

## Resolution

`scripts/sign-module.sh` now writes the `afterOptional` line between `after` and the sorted
settings. `scripts/check-module-signing.sh` signs a fixture with a throwaway P-256 key, rebuilds
the canonical payload from the manifest, verifies the signature with `openssl`, and checks that a
changed `afterOptional` is refused. `gate.sh` runs the check before the signed update smoke.

## Prevention

The gate now catches a canonical-payload drift before packaging or release. The signed `drg` and
`recipes` archives verify with `rl module verify` and install as `signed`.
