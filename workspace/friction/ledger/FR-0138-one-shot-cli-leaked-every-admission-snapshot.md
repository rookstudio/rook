# FR-0138: One-shot CLI leaked every admission snapshot

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/startup
- **Found:** 2026-12-14
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.Modules.Tests/LauncherModuleLoaderTests.cs
- **Guard:** gate: rook/scripts/package-cli.sh
- **Source:** `rook/src/Re.Cli.App/Program.cs`, `rook/src/Re.Modules/LauncherModuleLoader.cs`

## Symptom

After a day of development, `/tmp` held 18,225 `rl-module-load-*` directories. They accounted for
~102 GB of logical size and 39 GB of physical space on the btrfs volume, and every command still
spent time creating and removing a fresh copy of the 146 MB module set. `rl module list` was
~0.45 s and `rl status` ~1.2 s even after the per-file fsync was removed.

## Cause

`LauncherModuleLoader.Load` returns a `LauncherModuleSet` that owns the ephemeral snapshots and
deletes them only in `Unload`. The one-shot composition stored the result in a plain local, so no
code path ever called `Unload`; only the daemon and tests disposed their generations. The backup
`/tmp` trees therefore accumulated across every command, test run and gate invocation. A second
cost sat on top: even a correctly disposed run re-copied every module tree on every command, so
the snapshot logic was both leaky and write-amplifying.

## Resolution

The one-shot composition now declares `using var modules`, so process exit unloads the generation
and deletes every ephemeral tree. Admission also keeps a persistent snapshot under
`<cache>/module-snapshots/<id>/<fingerprint>`, keyed by the module directory's relative paths,
sizes, last-write ticks, symlink targets, Unix modes and the manifest bytes. A cache hit reuses
the verified bytes without copying; a change fills a new generation and keeps the previous one for
a daemon still running on it. Third-party assembly identities are stored beside each snapshot so
the conflict scan does not re-hash every shared dependency on every command. Persistent snapshots
are not registered as generation-owned, so `Unload` leaves them for the next process.

## Prevention

`PersistentSnapshotIsReusedAndSurvivesUnload` proves an unchanged module reuses one generation and
that unloading does not delete the cache. `EphemeralSnapshotIsDeletedWhenTheSetUnloads` proves the
generation actually owns and removes its temporary tree; the `using` declaration is the one-shot
caller of that contract. The packaged CLI smoke in `package-cli.sh` exercises the same startup path
before an artifact is accepted.
