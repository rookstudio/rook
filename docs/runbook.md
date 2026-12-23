# Release and operations runbook

Status: current · Owner: rook · Read next: [releasing.md](releasing.md)

## Linux x64 (verified on this host)

```bash
cd rook
./gate.sh                         # core gate, build, tests, publish, smoke
./scripts/install-local.sh --archive artifacts/rl-linux-x64.tar.gz
rl --version
rl module audit
./scripts/check-linux-package.sh artifacts/rl-linux-x64.tar.gz
```

`./scripts/install-local.sh` packages via `scripts/package-cli.sh` and installs (`--with-modules`
adds sibling module packages). `gate.sh` writes `artifacts/rl-linux-x64.tar.gz.sha256`; the installer
verifies the sibling checksum and fails closed on mismatch. Distribute archive and checksum together.

Install root: `${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli`, linked as `~/.local/bin/rl`. A future
desktop client uses `${XDG_DATA_HOME:-$HOME/.local/share}/rook/app`; none is packaged here.
`scripts/install.sh --uninstall` removes the CLI tree and links, preserving product data and
`rook/user-modules`.

Before the first write to an existing product DB each UTC day, the launcher writes a SQLite snapshot
to `product.db.backups/product-YYYYMMDD.db`, keeping the newest seven; read-only commands do not.
This is a backup of the current schema, not a migration. Restore: stop launcher/daemon, copy the
snapshot over `product.db`, remove stale `product.db-wal` and `product.db-shm`. It contains product
state (accounts, settings, instances, snapshots, module records); game files, content store and
ledger have their own roots.

### Backup

Game modules classify their content; the platform plans and writes one archive from declarations.

```bash
rl backup create                 # preview: archive path, per-game counts, omissions
rl backup create --yes
rl backup list
```

Default dir: `$XDG_DATA_HOME/rook-backups` (`~/.local/share/rook-backups`), or
`<portable-root>/backups`; each archive gets a `.sha256` sidecar; output must be outside every
backed-up root.

`recipe` (default) bundles metadata, profiles, module manifests and the SQLite snapshot; local-only
and modified content (cannot be re-fetched); records remote content with verified publisher, version
and digest in `backup-manifest.json` instead of copying; lists exclusions/unclaimed files with
reasons. `--mode files` copies every declared byte for offline archives:

```bash
rl backup create --mode files --out ~/rook-backups --yes
```

Game content below product data is stored under `rook/…`; external content (e.g. Prism instance)
under `games/<game>/<set>/…` with its original root in the manifest.

```bash
rl backup restore ~/rook-backups/rook-recipe-20261207-205526.tar.gz
rl backup restore ~/rook-backups/rook-recipe-20261207-205526.tar.gz --yes --allow-network
```

Restore verifies `.sha256` (or explicit `--sha256`), requires `backup-manifest.json` as first entry,
stages every file, checks bundled SHA-256 and writes only after `--yes`. Bundled files use per-file
staging/atomic renames; unlisted files stay. Remote references need `--allow-network`; each provider
re-fetches and verifies digests. Launcher binaries require `--include-launcher`; restart afterwards.
`product.db` stages as `product.db.restore`, adopted on next start; previous DB kept as
`product.db.pre-restore-*`. Restart after every restore. Missing local source, unreadable profile or
invalid remote digest refuses before writing. A module with no backup rules is an omission with
`complete: false`; external-store cards (e.g. Steam apps) are omissions by design and do not clear
`complete`.

Daemon paths: socket, `daemon.pid`, startup lease and per-run `daemon.token` under
`$XDG_RUNTIME_DIR/rook` (fallback `$XDG_DATA_HOME/rook/run`); Windows `%LOCALAPPDATA%\rook\run` has
the loopback endpoint and pid. Journals live under product state. Token is `0600` in `0700`,
regenerated each start. Stop with `rl daemon stop`; a stale pid is reported, not signalled.
`rl daemon cancel OPERATION` cancels the operation token; closing `rl attach --follow` does not.
`scripts/check-daemon-hot-reload.sh` (in `gate.sh`) proves install/remove reload in place.

Module lock/restore/rollback/update: `rl module lock` writes `modules.lock.json`; `rl module restore
[--lock PATH]` downloads exact archives and commits one journaled transaction; `rl module rollback <id>`
restores newest `.backups/<id>/<timestamp>` after trust validation (replaced tree becomes another
rollback point); `rl module registry update <id>|--all` resolves newer signed offers via the same
install path (local directories skipped, bundled never replaced; multi-package update is not one
transaction, inspect per-id results). `rl module audit` reports receipts whose dependency is missing
or version no longer in range; registry downloads live under `$XDG_CACHE_HOME/rook/registry`;
`rl module cache prune --dry-run|--yes` deletes only expired cache, never modules/receipts. Desktop
update stages `app.pending` for a future launcher; no packaged desktop here.

## Test and skip baselines

`gate.sh` compares each test assembly's passed+skipped total against `tests/test-baseline.txt` and
fails when one drops or an assembly disappears; `EXPECTED_SKIPS=0` is held both ways. After deliberate
test changes:

```bash
dotnet build --nologo
./scripts/update-test-baseline.sh
git diff tests/test-baseline.txt   # review, commit alone
```

The gate proves both mechanisms with `./gate.sh --probe-skip-baseline` and `--probe-test-baseline`
(CI runs both). Never hand-edit counts. With `RL_REQUIRE_SIGNED_MODULES=1`,
`scripts/publish-modules.sh` refuses unless `RL_MODULE_SIGNING_KEY` is set; the gate sets neither,
keeping the release archive reproducible without a signing key.

## Windows and macOS (native CI, live acceptance open)

Windows workflow builds native CLI, per-user installer and module suites; macOS workflow builds
Apple-silicon CLI and runs detached-daemon smoke. Windows service/socket, Secret Service-equivalent
storage, macOS Keychain and notarization lack an end-user acceptance run; do not claim signed/notarized
release until a native runner records the artifact and startup log.

## Release checks

Tag-triggered: `.github/workflows/release.yml` (launcher), `.github/workflows/sdk-release.yml` (SDK).
Procedure/assets in [`releasing.md`](releasing.md).

1. App and core gates green on the tag, `core_commit=`/`respect_version=` in `artifacts/BUILD-STAMP`; nightly workspace train green on `main`.
2. `VERSION` and packaged `rl --version` agree where they describe the same line; component versions labelled.
3. Module provenance, SDK consumer, package-only scaffold and module template checks pass.
4. `rl-linux-x64.tar.gz.sha256`, signed `SHA256SUMS`, `update.json` + `.sig` uploaded and verified by a real install; `check-release-update.sh` exercises the separate desktop bundle path from the same signed manifest.
5. No tag/push claimed without a reproduced CI run; private key stays outside the repo. Release remains blocked until the workflow has a recorded green run and a fresh-clone install.

## Native and remote gate status

| Gate | Evidence here | Missing |
|---|---|---|
| Linux x64 CLI | gate + `check-linux-package.sh` install/upgrade/uninstall + smoke | none for the tarball |
| Desktop client | typed daemon protocol and `Re.Daemon.Client` | separate C# client, packaging, desktop UI |
| Windows x64 | native workflow green; build, detached daemon smoke, module suites; package builds and silently installs/uninstalls per-user CLI | signed release, Windows update manifest, live game journey |
| macOS | native workflow green; Apple-silicon CLI + detached daemon smoke | live game journey, Keychain, signing, notarization, Gatekeeper |
| Remote/CI | `gate`/`workspace` workflows exist; workspace builds consumers against current `main` | verified push/tag/fresh-clone run; registry index published but release not exercised from CI |

These rows are blockers, not flaky checks; never mark them green from a Linux checkout.

## Interrupted delivery

Launcher swaps and module mutations are journaled under `rook/.transactions` and
`rook/user-modules/.transactions`; the next operation under the same lock rolls an interrupted set
back. If a crash left `rook/cli` missing, run the retained tree:

```bash
~/.local/share/rook/cli.previous/rl update rollback
```

A committed journal is deleted; backups stay for `rl update rollback` or `rl module rollback <id>`.
