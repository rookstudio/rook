# FR-0016: The old install root was abandoned without migration

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/install
- **Found:** 2026-12-04
- **Fixed:** 2026-12-14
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

## Resolution

Rook is pre-release with no users, so it has a clean-slate data policy: no startup path scans for
or imports an older product root, and the earlier explicit legacy-root importer has been removed.
A pre-release profile under an older root is not migrated; use a fresh profile. `--root`,
`RL_PORTABLE_ROOT` and a `rook.portable` marker still select a profile explicitly; `--root` does
not reinterpret a legacy layout.

## Prevention

`ProductPathsTests` locks root precedence and the portable layout, and `SqliteAppStoreTests` covers
profile store schema and refusal behavior.
