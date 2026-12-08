# FR-0022: The release gate loaded no modules

- **Status:** fixed
- **Severity:** p0
- **Area:** launcher/release
- **Found:** 2026-12-08
- **Fixed:** 2026-12-08
- **Guard:** gate: rook/gate.sh
- **Guard:** gate: rook/scripts/publish-modules.sh
- **Commit:** rook@8b0880d
- **Commit:** rook@49749dc
- **Commit:** rook-registry@8b5ca3e
- **Source:** release signing pass, 2026-12-08; no public issue

## Symptom

The archived `rl` produced by the release gate did not load the platform modules. The gate was green
because its module smoke ran under permissive trust, while the release path required signed modules;
a package could pass the smoke without proving that the shipped modules were trusted.

## Cause

Signing was enforced at publish time, but the archived smoke did not run under the release trust
policy. The two checks were not connected, so a load or trust failure could look like a signing
failure, and the gate did not reproduce the user's configuration.

## Resolution

The release artifacts were re-signed with the official anchors, and the gate loads the archived
modules. The release sets `RL_REQUIRE_SIGNED_MODULES=1`, so publishing refuses unsigned base
modules. Anchor rotation has a transition release with a previous-anchor window; update before the
previous anchor is retired.

## Prevention

`gate.sh` installs the archived artifact and asserts that the platform modules load;
`publish-modules.sh` refuses unsigned base modules when the release requires signatures. A
pinned-trust smoke that installs the archived artifact with the official module anchor is still a
gap.
