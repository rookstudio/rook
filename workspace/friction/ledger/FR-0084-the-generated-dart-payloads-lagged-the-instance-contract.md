# FR-0084: The generated Dart payloads lagged the instance contract

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/presentation
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** check: rook/scripts/check-gui-payloads.sh
- **Commit:** rook@434f05a
- **Source:** `rook/apps/desktop/lib/src/domain/payloads.g.dart`; `rook/protocol/payload-schemas.json`

## Symptom

The GUI payload check failed after the instance activity and metadata contract changed. The
generated Dart models and `payload-schemas.json` no longer matched the payload roots emitted by the
C# contract. A desktop build could decode the old shape only by accident.

## Cause

The application contract gained fields and a new payload root, but the generated artifacts were
not regenerated in the same change. The C# tests exercised the contract; nothing in them compared
the generated Dart surface. The drift reached the gate because the payload check runs separately.

## Resolution

Commit `434f05a` regenerated the payloads from the contract: **76 payload roots** and **137
models**. The generated file is now treated as build output, not a hand-maintained source.

## Prevention

`rook/scripts/check-gui-payloads.sh` re-runs the generator and fails on any diff. It also verifies
that every command declaration naming a `PayloadType` resolves to a real record. `verify.sh` and
the desktop job run it; a contract change without regeneration fails before merge.
