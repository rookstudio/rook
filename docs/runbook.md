# Release and operations runbook

## Linux x64 (verified on this host)

```bash
cd rook
./gate.sh                         # core gate, build, tests, publish, smoke, desktop package
./scripts/install.sh artifacts/rl-linux-x64.tar.gz
rl --version
rl module audit
./scripts/check-linux-package.sh artifacts/rl-linux-x64.tar.gz
./scripts/package-desktop.sh
./scripts/check-desktop-package.sh
XDG_DATA_HOME=/tmp/rook-desktop-test \
  ./scripts/install-desktop.sh artifacts/rook-desktop-linux-x64
```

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

On the first open of an existing product database each UTC day, the launcher writes a SQLite
snapshot to `product.db.backups/product-YYYYMMDD.db` and keeps the newest seven. This is a backup,
not a migration: it copies the already-validated current schema. To restore one, stop the launcher
and daemon, copy the chosen snapshot over `product.db`, and remove the stale `product.db-wal` and
`product.db-shm` files. The snapshot contains product state (accounts, settings, instances,
snapshots and module records); game files, the content store and ledger files have their own roots
and are not part of it.

### Full backup

A full archive contains the current `cli`/`app` trees and the durable data root, so the launcher,
user modules, game data below `rook/`, and the SQLite snapshot are one restore point. Previous
launcher trees, runtime sockets and the live `product.db`/WAL are not copied:

```bash
rl backup create --yes
rl backup list
```

The default directory is `$XDG_DATA_HOME/rook-backups` (`~/.local/share/rook-backups`), or
`<portable-root>/backups` for a portable install. Each archive gets a `.sha256` sidecar. Extra
paths, such as a game mod source directory, are archived under `external/`:

```bash
rl backup create --out ~/rook-backups --path ~/drg-mods --yes
```

`--mode recipe` keeps the small, re-downloadable part instead: JSON profiles, module manifests and
receipts, the `active-profile` pointer, and the SQLite product snapshot. It excludes `.pak`, `.dll`,
`.so`, `.zip` and other content files from the data root, so a mod.io-backed setup remains a recipe
rather than a copy of every downloaded mod:

```bash
rl backup create --mode recipe --out ~/rook-backups --yes
```

An explicit `--path` is a content choice even in recipe mode: the named file or directory is
archived in full under `external/`. Use it for local mod sources or a specific modified pak that
cannot be re-fetched byte-for-byte:

```bash
rl backup create --mode recipe --path ~/game-mod-sources --yes
```

After restoring a recipe, re-fetch URL/mod.io-backed entries with the owning game command, for
example `rl drg mods update all --allow-network --allow-write`. Local-only mods have no remote
source; use `--mode files` when those must travel in the archive.

To restore, stop the launcher and daemon, extract into a staging directory, then replace the
matching roots (or copy only `rook/drg`, `rook/user-modules/drg` and `external/drg-mods` for a DRG
setup). Do not restore over a running daemon or an open `product.db`.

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

## Windows and macOS (workflow present, not executed here)

The desktop packaging workflow builds native bundles with Flutter. Windows service/socket,
Secret Service-equivalent storage, macOS Keychain and notarization have not been exercised on a
native host in this checkout. Treat those as unverified risks; do not claim a signed/notarized
release until a native runner records the artifact and startup log.

## Release checks

The launcher release is tag-triggered through `.github/workflows/release.yml`; the SDK release is
tag-triggered through `.github/workflows/sdk-release.yml`. The full procedure and asset list live in
[`releasing.md`](releasing.md).

1. App and core gates green from the exact revisions pinned in the release workflow.
2. `VERSION`, `rookd --version`, desktop settings and the packaged `rl --version` agree where
   they describe the same product line; component-specific versions are labelled.
3. `check-desktop-package.sh`, module provenance, SDK package consumer, package-only SDK scaffold and
   module template checks pass. With the sibling `rook-modules` checkout, run
   `ROOK_MODULES_ROOT=../rook-modules ./scripts/check-library-desktop.sh` to exercise the optional
   local-library payloads and a supervised launch through the real daemon and gRPC edge.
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
| Windows x64 | workflow exists | no Windows host; cannot claim build, sockets, service or start |
| macOS | workflow exists | no macOS host; cannot claim Keychain, signing, notarization or Gatekeeper |
| Remote/CI | CI workflow exists with pinned core and ReLib revisions | no verified push/tag/fresh-clone run; the registry index is published but its release is not exercised from CI |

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
