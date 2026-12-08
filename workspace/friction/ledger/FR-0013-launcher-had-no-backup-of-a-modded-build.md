# FR-0013: A modded build had no backup path

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/backup
- **Found:** 2026-12-07
- **Fixed:** 2026-12-08
- **Guard:** test: rook/tests/Re.Cli.Tests/BackupTests.cs
- **Guard:** test: rook/tests/Re.Platform.Local.Tests/SqliteAppStoreTests.cs
- **Commit:** rook@3e3293b
- **Commit:** rook@a645843
- **Commit:** rook@548077d
- **Commit:** rook@6dbcf9d
- **Commit:** rook@25515e3
- **Commit:** rook@6fd6ed6
- **Source:** field report from a modded install, 2026-12-07; no public issue

## Symptom

A user with a modded DRG install could not back it up. The only prior art was a per-integration pak
rebuild, not a backup; the launcher had no full backup and the game modules had no backup rules, so
the user's build existed only in the live directory. After the first pass, games without rules were
still reported as completely backed up.

## Cause

Backup was treated as an optional game feature, not a platform operation, and plan completeness was
implicit instead of computed.

## Resolution

`rl backup` covers the launcher, its database and data; game modules declare automatic per-game
rules; restore verifies checksums and refuses cross-game overlap. Checksums detect corruption, not
tampering: archives are unencrypted and only as trustworthy as their source. The product database is
snapshotted daily with the newest seven retained, so command history has its own rollback point. A
game without rules is reported as incomplete instead of silently passing.

## Prevention

`BackupTests` covers full backups, per-game rules, restore verification and the incomplete marker.
Cross-game overlap is refused in the plan builder (`backup.overlap`) but has no dedicated test yet.
