# Packaging

## CLI and module artifacts

`./gate.sh` produces the game-free base:

- `artifacts/rl-linux-x64.tar.gz`: self-contained `rl` plus `modules/accounts` and
  `modules/sharing`; optional providers and games are separate packages.
- `artifacts/rl-linux-x64.tar.gz.sha256`: the digest written beside the archive; installers verify
  it automatically and fail closed on a mismatch. This is an integrity checksum, not a publisher
  signature.
- `artifacts/SHA256SUMS` and `artifacts/SHA256SUMS.sig`: the release list covering
  `rl-linux-x64.tar.gz` and, when built, `relauncher-desktop-linux-x64.tar.gz`, plus its detached
  ECDSA P-256 signature. The gate always writes the list; it signs it only when
  `RL_RELEASE_SIGNING_KEY` names the private key.

The gate needs the .NET 10 SDK, the Rust toolchain (`cargo`), `jq`, `bc`, `strings` (binutils),
`tar`, `sha256sum` (coreutils) and, on a first run, network access for the SDK package consumer
check. `protobuf-compiler` is required for the daemon.

Official game packages are built by the sibling
[rook-games](https://github.com/rookstudio/rook-games) repository, not by this gate. Its
`gate.sh` builds each game, runs its tests, creates the module archive under
`games/<id>/artifacts/`, and regenerates the child registry. The launcher gate deliberately does
not install games, so a green launcher result proves the base and never depends on one game being
present.

`scripts/publish-modules.sh` selects bundled modules by the manifest's `kind` and rejects game
modules, so the base archive cannot grow a game by accident. Host-owned platform assemblies,
native Skia/SQLite assets and XML documentation are stripped from every package, so a module
carries only its own code and private libraries. With `RL_REQUIRE_SIGNED_MODULES=1` it refuses to
publish unless `RL_MODULE_SIGNING_KEY` is set; the gate sets neither. User installs target
`$XDG_DATA_HOME/relauncher/user-modules`, outside both the CLI and desktop install roots.

## Release checksums and signature

`scripts/release-checksums.sh artifacts` writes `SHA256SUMS` in `sha256sum` format, sorted by
filename, for whichever of the two release archives exist. It is idempotent, and rewriting the file
drops a stale `SHA256SUMS.sig` because the signature covers the file bytes. `./gate.sh` runs it after
the last artifact-producing step, so the list always describes what that run published.

`scripts/sign-release.sh artifacts <ec-private-key.pem>` signs `SHA256SUMS` with
`openssl dgst -sha256 -sign` and writes raw DER to `SHA256SUMS.sig`. It refuses a missing sums file
and a non-P-256 key. The private key stays on the publisher's machine: the gate reads it from
`RL_RELEASE_SIGNING_KEY` only when that variable is set, and never copies it into `artifacts/`.
Signing is optional, so an ordinary gate run never depends on the key.

The installers verify `SHA256SUMS.sig` against the official public key embedded in
`scripts/install.sh` and `scripts/install-desktop.sh` (the same bytes as
`rook-registry/keys/official-registry-public.pem`) before trusting any digest in `SHA256SUMS`, and
then hash the archive itself. A bad signature or an archive missing from the list is fatal. That
proves the digest came from the release key rather than from the download host; it does not prove
who wrote the installer, since the embedded key is the anchor. Verify or rebuild the installer
through a separate channel when that matters, and rotate the key only by shipping a new installer
that embeds the replacement. `RL_RELEASE_TRUST_KEY=<public.pem>` swaps the anchor for a deployment
that publishes its own release (and for the package check's throwaway key); it is separate from
`RL_REGISTRY_TRUST_KEY` and `RL_MODULE_TRUST_KEY`.

`scripts/check-linux-package.sh` covers the path: it generates a throwaway P-256 key in its temp
directory, signs a copy's `SHA256SUMS`, installs against that key through `RL_RELEASE_TRUST_KEY`,
and requires a modified archive to be rejected before anything is written.

## Install layout

```text
$XDG_DATA_HOME/relauncher/
  cli/        # CLI binary + bundled modules (install.sh)
  app/        # desktop bundle (install-desktop.sh)
  user-modules/
```

Runtime daemon state lives outside that tree under `$XDG_RUNTIME_DIR/relauncher`: the per-run
`daemon.token` (`0600`, directory `0700`), the Rust adapter's `relaunchd.pid`, and the C# background
daemon's `daemon.pid` and Unix socket.
The Rust `relaunchd` adapter listens on loopback TCP rather than a Unix socket, and every RPC to it
presents the token in `x-relauncher-token`; the token is regenerated on each daemon start.

`scripts/install.sh` replaces `cli` by staging and rename and links `~/.local/bin/rl`; a previous
CLI tree at `app` (contains `rl`, no `run.sh`) is migrated to `cli` first. `install-desktop.sh`
does the same staging+rename for `app`, verifies signed `SHA256SUMS` or an archive's sibling
`.sha256` when one is given, and refuses while the installed desktop process is running. Neither
uninstall touches the other root or `user-modules`.

## Desktop packaging

The Linux x64 package is built and layout-checked by `gate.sh` when Flutter is available; the
Windows and macOS runners remain unexercised. The Flutter
project contains `linux/`, `windows/` and `macos/` runners, but Windows and macOS have not been
built or launched on their native runners here.

`.github/workflows/desktop-packaging.yml` is a manual workflow that checks out submodules, builds
the Windows and macOS bundles on their native GitHub runners and uploads them. It is not part of
the Linux gate and has not been run from this workstation; a push to the configured remote is
required to execute it.

## Linux x64 (verified)

```bash
cd rook/apps/desktop
flutter build linux --release
```

The bundle is `build/linux/x64/release/bundle/`; `scripts/desktop.sh` starts it with the local
daemon and the published `rl` modules.

## Windows (not exercised here)

Run on a Windows host with the Visual Studio C++ workload:

```powershell
cd rook\apps\desktop
flutter config --enable-windows-desktop
flutter build windows --release
```

The expected bundle is `build\windows\x64\runner\Release\`; the daemon and `rl` modules are
separate artifacts and must be placed beside the app according to the deployment layout. Do not
treat a successful Linux build as evidence for Windows path, credential-store or process-boundary
behavior.

## macOS (not exercised here)

Run on a macOS host with Xcode command-line tools:

```bash
cd rook/apps/desktop
flutter config --enable-macos-desktop
flutter build macos --release
```

The expected bundle is `build/macos/Build/Products/Release/relauncher_desktop.app`. Signing,
notarization and Keychain behavior are untested.

## Known gaps

- The Steam path fixtures cover Windows/macOS/macOS Application Support/Flatpak shapes, but not a
  real client on those platforms.
- Windows/macOS daemon sockets, secret storage, process supervision and single-file `rl` packaging
  have not been exercised.
- The desktop package step is skipped when `flutter` is absent, so a gate run on a Flutter-less host
  proves the CLI and not the desktop bundle.
- Release signatures authenticate the checksums, not the installer: the embedded public key is the
  anchor, so a replaced installer replaces the anchor.
- The desktop package currently targets Linux x64 only in the repository's automated gate.
