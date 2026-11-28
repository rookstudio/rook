# Release and operations runbook

## Linux x64 (verified on this host)

```bash
cd rook
./gate.sh                         # core gate, build, tests, publish, smoke, desktop package
./scripts/install.sh artifacts/rl-linux-x64.tar.gz
rl --version
rl module audit
./scripts/package-desktop.sh
./scripts/check-desktop-package.sh
XDG_DATA_HOME=/tmp/relauncher-desktop-test \
  ./scripts/install-desktop.sh artifacts/relauncher-desktop-linux-x64
```

The desktop package carries `relaunchd`, `rl`, the modules and a `VERSION` file. `run.sh` requires
the bundled daemon (`RL_REQUIRE_DAEMON=1`), refuses a version mismatch between `VERSION` and
`relaunchd`, starts the daemon on loopback `47654`, and stops it when the window closes. A failed
handshake is an error, never a silent fake backend.

User-level desktop install writes only:

- `$XDG_DATA_HOME/relauncher/app/` — the bundle;
- `$XDG_DATA_HOME/applications/relauncher.desktop`;
- `$XDG_DATA_HOME/icons/hicolor/scalable/apps/relauncher.svg`.

Separately installed games live in `$XDG_DATA_HOME/relauncher/user-modules/`, outside the bundle,
so an upgrade or uninstall never deletes them. `install-desktop.sh --uninstall` removes the bundle,
desktop entry and icon, and preserves game modules and product data. The CLI tarball's
`scripts/install.sh` remains separate; `--uninstall` removes only its `rl` install.

Daemon paths: socket and pid live under `$XDG_RUNTIME_DIR/relauncher`; the daemon journal lives under
the product state directory. Stop it with `rl daemon stop`. A stale pid is reported, not signalled.

`rl daemon cancel OPERATION` asks the daemon to cancel the operation's own token; closing an
`rl attach --follow` view does not cancel work. `rl daemon probe --seconds N` submits a side-effect-free
diagnostic operation so attach/detach/cancel can be exercised without a game. `scripts/check-daemon-attach.sh`
runs that journey against a throwaway home and is part of `gate.sh`.

Module rollback: `rl module rollback <id>` restores the newest `.backups/<id>/<timestamp>` after
validating it with the current trust policy; the replaced tree becomes another rollback point.

## Windows and macOS (workflow present, not executed here)

The desktop packaging workflow builds native bundles with Flutter. Windows service/socket,
Secret Service-equivalent storage, macOS Keychain and notarization have not been exercised on a
native host in this checkout. Treat those as unverified risks; do not claim a signed/notarized
release until a native runner records the artifact and startup log.

## Release checks

1. App and core gates green from the exact revisions pinned in CI.
2. `VERSION`, `relaunchd --version`, desktop settings and the packaged `rl --version` agree where
   they describe the same product line; component-specific versions are labelled.
3. `check-desktop-package.sh`, module provenance, SDK package consumer and module template checks
   pass.
4. No tag or push is claimed without a reproduced CI run. The `origin` remote is configured, but
   the registry index and production signing key are not published, so release publication remains
   blocked.

## Native and remote gate status

| Gate | Evidence here | What is missing |
|---|---|---|
| Linux x64 CLI | gate + `scripts/check-linux-package.sh` install/upgrade/uninstall + smoke | none for the tarball |
| Linux x64 desktop | versioned bundle, `.desktop`, package check | clean-VM window start / screenshot |
| Windows x64 | workflow exists | no Windows host; cannot claim build, sockets, service or start |
| macOS | workflow exists | no macOS host; cannot claim Keychain, signing, notarization or Gatekeeper |
| Remote/CI | CI workflow exists with pinned core and ReLib revisions | no verified push/tag/fresh-clone run; registry index unpublished |

These rows are blockers, not flaky checks. They must not be marked green from a Linux checkout.
