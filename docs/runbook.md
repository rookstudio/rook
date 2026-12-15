# Release and operations runbook

Status: current · Owner: rook · Read next: [releasing.md](releasing.md)

## Linux x64 (verified on this host)

```bash
cd rook
./gate.sh                         # core gate, build, tests, publish, smoke, desktop package
./scripts/install-local.sh --archive artifacts/rl-linux-x64.tar.gz
rl --version
rl module audit
./scripts/check-linux-package.sh artifacts/rl-linux-x64.tar.gz
./scripts/package-desktop.sh
./scripts/check-desktop-package.sh
XDG_DATA_HOME=/tmp/rook-desktop-test \
  ./scripts/install-desktop.sh artifacts/rook-desktop-linux-x64
```

Without a full gate run, `./scripts/install-local.sh` packages the checkout with
`scripts/package-cli.sh` and installs it; `--with-modules` also installs module packages built in
sibling `rook-games`/`rook-modules` checkouts.

`gate.sh` writes `artifacts/rl-linux-x64.tar.gz.sha256`; the installer verifies that sibling file
when it is present and fails closed on a mismatch. Publish or distribute the archive and its
checksum together.

Install roots are separate:

- `${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli` — the CLI binary and bundled modules,
  exposed as `~/.local/bin/rl`.
- `${XDG_DATA_HOME:-$HOME/.local/share}/rook/app` — the desktop bundle.

`scripts/install.sh --uninstall` removes only the CLI tree and its symlink.
`scripts/install-desktop.sh --uninstall` removes only `app`, the desktop entry and the icon. Both
preserve product data and `rook/user-modules`.

Immediately before the first write to an existing product database each UTC day, the launcher
writes a SQLite snapshot to `product.db.backups/product-YYYYMMDD.db` and keeps the newest seven. A
read-only command does not create the daily snapshot. This is a backup, not a migration: it copies
the already-validated current schema. To restore one, stop the launcher and daemon, copy the chosen
snapshot over `product.db`, and remove the stale `product.db-wal` and `product.db-shm` files. The
snapshot contains product state (accounts, settings, instances, snapshots and module records); game
files, the content store and ledger files have their own roots and are not part of it.

### Backup

Each game module classifies its own content; the platform plans and writes one archive from those
declarations. Nothing is selected by a hand-written path list.

```bash
rl backup create                 # preview: archive path, per-game counts, omissions
rl backup create --yes
rl backup list
```

The default directory is `$XDG_DATA_HOME/rook-backups` (`~/.local/share/rook-backups`), or
`<portable-root>/backups` for a portable install. Each archive gets a `.sha256` sidecar. The output
must be outside every backed-up root.

`recipe` is the default and the useful restore point:

- metadata, profiles, module manifests and the SQLite product snapshot are bundled;
- local-only and locally modified content is bundled, because it cannot be re-fetched;
- remote content with a verified publisher, version and digest is recorded in
  `backup-manifest.json` instead of copied;
- deliberate exclusions and unclaimed non-metadata files are listed in the manifest with reasons.

For the DRG profile on this host that means the 12 KB local pak travels with the archive while the
19 mod.io paks are re-fetched from their pinned file ids. Minecraft applies the same rule to
Modrinth artifacts, local jars, Prism index files and player saves.

`--mode files` copies every declared byte, including remote content, for an offline archive:

```bash
rl backup create --mode files --out ~/rook-backups --yes
```

Game content below the product data root is stored under `rook/…`; external content such as a
Prism instance is stored under `games/<game>/<set>/…` with its original root in the manifest.

Restore previews first, then applies:

```bash
rl backup restore ~/rook-backups/rook-recipe-20261207-205526.tar.gz
rl backup restore ~/rook-backups/rook-recipe-20261207-205526.tar.gz \
  --yes --allow-network
```

The command verifies the `.sha256` sidecar (or an explicit `--sha256`), requires
`backup-manifest.json` as the first archive entry, stages every file, checks each bundled SHA-256,
and writes only after `--yes`. Bundled data and game files are applied with per-file staging and
atomic renames; files not named by the archive are left alone. Remote references require
`--allow-network`; each game's provider re-fetches them and verifies their digests. Launcher
binaries are refused unless `--include-launcher` is passed, and a restart is required afterwards.

`product.db` is staged as `product.db.restore`, never overwritten under the running process. The
next launcher start adopts it before opening the store and keeps the previous database as
`product.db.pre-restore-*`. Restart the launcher after every restore, including a recipe that only
changed game files.

A recipe is not automatically complete merely because it is small: a missing local source, an
unreadable profile or an invalid remote digest makes the command refuse before writing. A game
module with no backup rules does not block the archive; it is listed as an omission and the
manifest reports `complete: false`, so the gap is visible instead of silent. External-store cards
(for example Steam apps) are omissions by design and do not clear `complete`.

The desktop package carries `rookd`, `rl`, the modules and a `VERSION` file. `run.sh` requires
the bundled edge (`RL_REQUIRE_DAEMON=true` at build time), refuses a version mismatch between `VERSION` and
`rookd`, starts the C# operation daemon and then `rookd` on loopback `47654`, and stops
both it started when the window closes. A failed handshake is an error, never a silent fake
backend. User-level desktop install writes only:

- `$XDG_DATA_HOME/rook/app/` — the bundle;
- `$XDG_DATA_HOME/applications/rook.desktop`;
- `$XDG_DATA_HOME/icons/hicolor/scalable/apps/rook.svg`.

It stages a new bundle and replaces the old tree by rename, and refuses to run while
`$XDG_DATA_HOME/rook/app/rook_desktop` is running. Pass an archive instead of a
directory to verify its sibling `.sha256` (or `--sha256 HEX`); `--no-verify` is the explicit
opt-out.

Daemon paths: the C# background daemon's Unix socket and `daemon.pid`, and the Rust adapter's
per-run token and `rookd.pid`, live under `$XDG_RUNTIME_DIR/rook` (or the
`$XDG_STATE_HOME`/`$HOME/.local/state` fallback for the token and state); journals live under the
product state directory. The token is
`0600` in a `0700` directory; every RPC to the Rust adapter, which listens on loopback TCP, must
carry it in `x-rook-token`. Stop the C# daemon with `rl daemon stop`. A stale pid is reported,
not signalled.

`rl daemon cancel OPERATION` asks the daemon to cancel the operation's own token; closing an
`rl attach --follow` view does not cancel work. `rl daemon probe --seconds N` submits a side-effect-free
diagnostic operation so attach/detach/cancel can be exercised without a game. `scripts/check-daemon-attach.sh`
runs that journey against a throwaway home and is part of `gate.sh`.

Module lock/restore: `rl module lock` writes `modules.lock.json`; `rl module restore
[--lock PATH]` downloads the exact archives it names and commits one journaled transaction. Module
rollback: `rl module rollback <id>` restores the newest `.backups/<id>/<timestamp>` after
validating it with the current trust policy; the replaced tree becomes another rollback point.
`rl module registry update <id>` or `rl module registry update --all` resolves newer signed registry
offers and uses the same install path; a module installed from a local directory is skipped, and a
bundled module is never replaced. A multi-package update is not one transaction, so inspect the
per-id result before assuming every dependency moved.

## Test and skip baselines

`gate.sh` compares every test assembly's passed+skipped total against `tests/test-baseline.txt` and
fails when one drops (a deleted test, or a whole assembly disappearing). It also keeps
`EXPECTED_SKIPS=0` in both directions. After deliberately adding or removing tests:

```bash
dotnet build --nologo
./scripts/update-test-baseline.sh
git diff tests/test-baseline.txt   # review, then commit it on its own
```

The gate proves both mechanisms can fail with `./gate.sh --probe-skip-baseline` and
`./gate.sh --probe-test-baseline`; CI runs both. Never hand-edit counts to make a red suite green.

Publishing can require signed base modules: with `RL_REQUIRE_SIGNED_MODULES=1`,
`scripts/publish-modules.sh` refuses to run unless `RL_MODULE_SIGNING_KEY` is set. The gate does
not set either variable, so the release archive remains reproducible without a signing key.

## Windows and macOS (native CI, live acceptance still open)

The Windows workflow builds the native CLI, daemon, desktop bundle and module suites; the macOS
workflows build the Apple-silicon CLI, daemon, recipes runtime and Minecraft suites, and run the
detached-daemon smoke. Windows service/socket, Secret Service-equivalent storage, macOS Keychain,
notarization and signed desktop startup have not been exercised as an end-user acceptance run.
Treat those as unverified risks; do not claim a signed/notarized release until a native runner
records the artifact and startup log.

## Release checks

The launcher release is tag-triggered through `.github/workflows/release.yml`; the SDK release is
tag-triggered through `.github/workflows/sdk-release.yml`. The full procedure and asset list live in
[`releasing.md`](releasing.md).

1. App and core gates green on the tagged commit, with the `core_commit=` / `respect_version=`
   lines recorded in `artifacts/BUILD-STAMP`; the nightly workspace train is green on the same
   `main`.
2. `VERSION`, `rookd --version`, desktop settings and the packaged `rl --version` agree where
   they describe the same product line; component-specific versions are labelled.
3. `check-desktop-package.sh`, module provenance, SDK package consumer, package-only SDK scaffold and
   module template checks pass. With the sibling `rook-modules` checkout, run
   `ROOK_MODULES_ROOT=../rook-modules ./scripts/check-library-desktop.sh` to publish both bundled
   library modules and exercise the unified library payloads plus a supervised local launch through
   the real daemon and gRPC edge.
4. `rl-linux-x64.tar.gz.sha256`, signed `SHA256SUMS`, and `update.json` plus `.sig` are uploaded and
   verified by a real install; `check-release-update.sh` also applies and rolls back a synthetic
   desktop artifact from the same signed manifest.
5. No tag or push is claimed without a reproduced CI run. The private signing key stays outside the
   repository. A release is still blocked until the release workflow has a recorded green run and a
   fresh-clone install is recorded. Artifacts carry a signed checksum; the installer binary itself
   remains the trust anchor.

## Native and remote gate status

| Gate | Evidence here | What is missing |
|---|---|---|
| Linux x64 CLI | gate + `scripts/check-linux-package.sh` install/upgrade/uninstall + smoke | none for the tarball |
| Linux x64 desktop | versioned bundle, `.desktop`, package check when Flutter is installed | `gate.sh` skips the package step without Flutter; clean-VM window start / screenshot |
| Windows x64 | native workflow green; build, daemon endpoint and module suites; package job builds and silently installs/uninstalls the per-user installer | no signed release, Windows update manifest or live game journey |
| macOS | native workflow green; Apple-silicon CLI, daemon smoke, recipes and Minecraft suites | no live game journey, desktop startup, Keychain, signing, notarization or Gatekeeper |
| Remote/CI | `gate` and `workspace` workflows exist; the workspace check builds consumers against current `main` | no verified push/tag/fresh-clone run; the registry index is published but its release is not exercised from CI |

These rows are blockers, not flaky checks. They must not be marked green from a Linux checkout.

## Interrupted delivery

Launcher swaps and module mutations are journaled under `rook/.transactions` and
`rook/user-modules/.transactions`. The next operation under the same lock rolls an interrupted set
back. If a crash left `rook/cli` missing, run the retained tree directly:

```bash
~/.local/share/rook/cli.previous/rl update rollback
```

A committed journal is deleted; the backups stay for `rl update rollback` or
`rl module rollback <id>`. `rl module audit` reports a receipt whose dependency is missing or whose
installed version no longer satisfies the recorded range. Registry downloads live under
`$XDG_CACHE_HOME/rook/registry`; `rl module cache prune --dry-run` previews removal and
`rl module cache prune --yes` deletes only expired cache, never installed modules or receipts.
Desktop in-app updates stage `app.pending`; the packaged `run.sh` swaps it before starting Flutter.
