# FR-0016: The old install root was abandoned without migration

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/install
- **Found:** 2026-12-04
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Platform.Local.Tests/ProductPathsTests.cs
- **Guard:** test: rook/tests/Re.Platform.Local.Tests/SqliteAppStoreTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/LegacyRootImportTests.cs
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

Rook still does not scan for or silently migrate an old root. An explicit user-requested importer
now exists: `rl profile import --from <legacy-root> [--backup-out <dir>] [--yes]` uses
`LegacyRootImporter` from `Re.Platform.Local`. Without `--yes` it only inspects the source and
reports files, sizes, database schema and the planned backup. With `--yes` it writes a deterministic
`tar.gz` backup with a SHA-256 sidecar, verifies the backup before touching the active target, then
extracts and stages only the verified files into the active data root; a legacy schema 0 database is
upgraded only in the staged copy, validated, and handed to the next start as `product.db.restore`.
Schema 1 is accepted, newer/unknown/corrupt databases are refused, overlapping roots and symlinked
sources are refused, a non-empty target or pending restore is refused, and the old tree is read-only
throughout. `--root`, `RL_PORTABLE_ROOT` and a `rook.portable` marker still select a profile
explicitly; `--root` does not reinterpret a legacy layout.

## Prevention

`LegacyRootImportTests` covers preview-without-writing, verified backup plus staged restore with an
unchanged old tree, schema-0 upgrade only in staging, future/corrupt database refusal, non-empty
target refusal, tampered-backup verification failure and overlapping-root refusal. `ProductPathsTests`
locks root precedence and the portable layout, and `SqliteAppStoreTests` covers normal profile store
migration/refusal behavior.
