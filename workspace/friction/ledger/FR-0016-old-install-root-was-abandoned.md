# FR-0016: The old install root was abandoned without migration

- **Status:** accepted
- **Severity:** p1
- **Area:** launcher/install
- **Found:** 2026-12-04
- **Guard:** test: rook/tests/Re.Platform.Local.Tests/ProductPathsTests.cs
- **Guard:** test: rook/tests/Re.Platform.Local.Tests/SqliteAppStoreTests.cs
- **Commit:** rook@374748a
- **Commit:** rook@609d6b8
- **Source:** `reports/hytale-integration-2026-12-04.md` §3.8

## Symptom

After the `relauncher` → `rook` rename, accounts, modules and `product.db` stayed in
`~/.local/share/relauncher`. The new CLI opened a clean `~/.local/share/rook`, so an upgrade looked
like data loss.

## Cause

The install root was a hardcoded XDG/AppData path. Renaming it shipped without a migration or an
explicit choice.

## Decision

Rook does not scan for or silently migrate an old root. `--root`, `RL_PORTABLE_ROOT` or a
`rook.portable` marker select a profile explicitly, and schema 0 is refused rather than migrated.

`--root` selects a profile layout; it does not reinterpret a legacy one. The old directory is left
untouched. The accepted cost is that old data is not usable until a user-requested importer exists.
A first-run warning for a detected legacy root is not implemented. Exit condition: a one-time
importer that writes a verified backup before touching the old tree.

## Prevention

`ProductPathsTests` locks the root precedence and the portable layout; `SqliteAppStoreTests` asserts
that schema 0 is refused. No test yet asserts that a legacy tree is ignored, so the warning gap is
real.
