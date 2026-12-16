# Packaging

Status: current · Owner: rook · Read next: [delivery.md](delivery.md), [releasing.md](releasing.md)

## CLI and module artifacts

`scripts/package-cli.sh` owns the CLI packaging block: it cleans the Release trees, publishes `rl`
and `rl-complete`, publishes the bundled base modules, strips host-owned assemblies, packs the SDK
feed and writes the archive with its checksum. `gate.sh` calls it after its checks, and
`scripts/install-local.sh` calls it to install the current checkout without a full gate run, so both
paths produce and validate one artifact shape.

`./gate.sh` produces the game-free base:

- `artifacts/rl-linux-x64.tar.gz`: self-contained `rl`, its native libraries beside it
  (`libSkiaSharp.so`, `libe_sqlite3.so`), `rl-complete`, `release-inventory.json`,
  `modules/accounts`, `modules/sharing`, the bundled base modules, `sdk-feed/` with the matching
  `Re.Module.Contracts`, `Re.Module.Sdk` and `Re.Module.Testing` packages, the release-owned
  `catalog/v1/read-models/command-surface.json` seed for first-run passive help, and the Linux
  x86-64 prototype confinement helper at `native/rook-sandbox`. Optional providers and games are separate
  packages. Native libraries travel unextracted beside the single-file managed host so a passive
  command does not create a hash directory under `$HOME/.net`.
- `artifacts/rl-linux-x64.tar.gz.sha256`: the digest written beside the archive; installers verify
  it automatically and fail closed on a mismatch. This is an integrity checksum, not a publisher
  signature.
- `artifacts/SHA256SUMS` and `artifacts/SHA256SUMS.sig`: the release list covering
  `rl-linux-x64.tar.gz` and, when built, `rook-desktop-linux-x64.tar.gz`, plus its detached
  ECDSA P-256 signature. The gate always writes the list; it signs it only when
  `RL_UPDATE_SIGNING_KEY` names the private key.

The gate needs the .NET 10 SDK, the Rust toolchain (`cargo`), `jq`, `bc`, `strings` (binutils),
`tar`, `sha256sum` (coreutils) and, on a first run, network access for the SDK package consumer
check. `protobuf-compiler` is required for the daemon.

`rl --version` prints the launcher version, the module contract version (`ModuleContract.Version`,
currently `4`) and the bundled `Re.Module.Contracts` assembly version (`4.0.0.0`), so a deployed
binary states both sides of the module compatibility boundary without loading a module.

Official game packages are built by the sibling
[rook-games](https://github.com/rookstudio/rook-games) repository, not by this gate. Its
`gate.sh` builds each game, runs its tests, creates the module archive under
`games/<id>/artifacts/`, and regenerates the child registry. The launcher gate deliberately does
not install games, so a green launcher result proves the base and never depends on one game being
present.

`scripts/publish-modules.sh` selects bundled modules by the manifest's `kind` and rejects game
modules, so the base archive cannot grow a game by accident. It also publishes the two bundled
library modules from the sibling `rook-modules` checkout (`library`, `library.local`), selected by
`distribution: bundled`; optional registry modules in that checkout are skipped. The optional
`proton` provider is packaged from `rook-modules` with `scripts/package-module.sh` and published
under the `proton` child registry; `library.import`, `library.install` and `library.metadata` are
published under the `library` child registry. It publishes each module with the
manifest's `version` passed as `-p:ModuleVersion`, so the module assembly and the manifest describe the
same release; an explicit `AssemblyVersion` on a shared contract assembly is not overridden by the
publish command. Every packaged module on this release line
is built against host contract 4 (`Re.Module.Contracts` package 0.1.0-pre, assembly 4.0.0.0) and
declares `minHostApi: 4`; a module built against another
contract major is refused before its assembly is loaded, so packaging a stale binary is not a
working shortcut.

Host-owned assemblies are stripped from every package: `check-module-provenance.sh --strip`
removes anything the host shares, including `Re.Module.Contracts` and `Re.Module.Sdk` (which are
platform contracts despite their `Re.Module.*` names), native Skia/SQLite assets and XML
documentation, so a module carries only its own code and private libraries. After stripping it
rescans the package and fails if any `platform-contract` DLL is still present. Module-owned
libraries such as `Re.Steam` and `Re.GameKit` stay in the package; when more than one module ships the same one,
their bytes must agree.

Module publishes are RID-specific by default: `linux-x64` unless `RID` is set, or unless
`--rid <rid>` is passed to the packaging script. `--portable` or `RL_MODULE_PORTABLE=1` omits
`--runtime`, producing a portable (non-RID-specific) package for local or evaluator use. The
release scripts keep the `linux-x64` default; portability is opt-in and not a release default.
With `RL_REQUIRE_SIGNED_MODULES=1` the base publish refuses to run unless `RL_MODULE_SIGNING_KEY`
is set; the gate sets neither. User installs target `$XDG_DATA_HOME/rook/user-modules`, outside
both the CLI and desktop install roots.

The game and official-module packagers also read the version from `module.json` for the publish
properties and the archive name (`<id>-<version>.tar.gz`), and fail before building when the
registry source entry under `registries/<registry>/modules/` declares a different version or
points its `package.url` at another filename. `build-registry.py` then hashes the staged archive
into `registry.json`. Generated `artifacts/`, `registry.json` and `packages/` outputs remain
ignored by Git.

## Authoring a module package

An external author uses the launcher, not the official repository scripts:

```bash
rl module check <module-dir> --tests --load
rl module pack <module-dir> --key publisher.pem
rl module verify <package.tar.gz> --trust-key publisher-public.pem --trust-mode pinned
```

`check` reads the manifest with the host reader, builds or tests the tree and checks the entry and
dependency ABI. `pack` publishes for the host RID, strips the same host-owned set as
`check-module-provenance.sh`, writes `provenance.json`, signs version 5 when a key is supplied,
verifies the staged package and writes `<id>-<version>.tar.gz` with sorted entries and epoch
timestamps. `--portable`, `--rid`, `--output` and `--from-publish` cover the cases the official
scripts handled separately. `verify` inspects the manifest, trust, ABI, entry metadata, dependencies and file tree without
loading the assembly; `--load` requests the same structural entry check and never executes module
code.

Before a package enters a registry, the publisher runs the same native gate over the whole child
registry:

```bash
rl module registry check registries/acme --trust-key keys/acme-public.pem
```

The command reads every `modules/*.json` entry, hashes the exact `package.url` archive, extracts it
with the launcher archive limits, matches the manifest id/version/kind/host API and `after` edges,
inspects every managed DLL for the contract major, rejects host-owned assemblies, PDB/XML files and
unreferenced archives, verifies `provenance.json`, and requires the package signature to satisfy
the supplied key. It never executes package code. The official `rook-registry` release script runs
this gate with `keys/official-module-public.pem` and `--require-all` before it creates a tag,
release or registry branch, so an unsigned or tampered archive cannot be published.

## Release checksums and signature

`scripts/release-checksums.sh artifacts` writes `SHA256SUMS` in `sha256sum` format, sorted by
filename, for whichever of the two release archives exist. It is idempotent, and rewriting the file
drops a stale `SHA256SUMS.sig` and `SHA256SUMS.sig.next` because both signatures cover the file
bytes. `./gate.sh` runs it after the last artifact-producing step, so the list always describes what
that run published.

`scripts/sign-release.sh artifacts <ec-private-key.pem>` signs `SHA256SUMS` with
`openssl dgst -sha256 -sign` and writes raw DER to `SHA256SUMS.sig`. It refuses an official key
outside GitHub Actions unless `RL_RELEASE_SIGNING=1` acknowledges a manual release, and refuses a
missing sums file and a non-P-256 key. The private key stays on the publisher's machine: the gate reads it from
`RL_UPDATE_SIGNING_KEY` only when that variable is set, and never copies it into `artifacts/`.
Signing is optional, so an ordinary gate run never depends on the key. For a rotation release, set
`RL_UPDATE_PREVIOUS_SIGNING_KEY` to the old key: the primary `.sig` is old-signed and `.sig.next` is
signed by `RL_UPDATE_SIGNING_KEY`. `scripts/build-update-manifest.sh` follows the same convention for
`update.json.sig` and `update.json.sig.next`.

The installers verify `SHA256SUMS.sig` against the official public key embedded in
`scripts/install.sh` and `scripts/install-desktop.sh` (the update anchor embedded in
`OfficialTrust`) before trusting any digest in `SHA256SUMS`, and
then hash the archive itself. A bad signature or an archive missing from the list is fatal. A
rotation release keeps the primary `.sig` old-signed and adds `.sig.next` signed by the replacement
anchor; installers and launchers try the primary first and then the alternate over the same bytes.
That lets old clients install the transition release while a launcher that already embeds the new
anchor verifies the same release. A normal release publishes only `.sig`. That proves the digest
came from a configured release key rather than from the download host; it does not prove who wrote
the installer, since the embedded key is the anchor. Verify or rebuild the installer through a
separate channel when that matters. `RL_UPDATE_TRUST_KEY=<public.pem>` swaps the update anchor for a
deployment that publishes its own release (and for the package check's throwaway key);
`RL_UPDATE_PREVIOUS_TRUST_KEY=<public.pem>` additionally accepts the old anchor during a rotation
window. Registry, module and revocation anchors are replaced independently by
`RL_REGISTRY_TRUST_KEY`, `RL_MODULE_TRUST_KEY`/`RL_MODULE_TRUST_KEYS` and
`RL_REVOCATION_TRUST_KEY`.

`scripts/check-linux-package.sh` covers the path: it generates a throwaway P-256 key in its temp
directory, signs a copy's `SHA256SUMS`, installs against that key through `RL_UPDATE_TRUST_KEY`,
and requires a modified archive to be rejected before anything is written.

## Install layout

```text
$XDG_DATA_HOME/rook/
  cli/        # CLI binary + bundled modules (install.sh)
  app/        # desktop bundle (install-desktop.sh)
  user-modules/
```

Runtime daemon state lives outside that tree under `$XDG_RUNTIME_DIR/rook`: the per-run
`daemon.token` (`0600`, directory `0700`), the Rust adapter's `rookd.pid`, and the C# background
daemon's `daemon.pid` and Unix socket.
The Rust `rookd` adapter listens on loopback TCP rather than a Unix socket, and every RPC to it
presents the token in `x-rook-token`; the token is regenerated on each daemon start.

`scripts/install.sh` replaces `cli` by staging and rename and links `~/.local/bin/rl`.
`install-desktop.sh` does the same staging+rename for `app`, verifies signed `SHA256SUMS` or an
archive's sibling `.sha256` when one is given, and refuses while the installed desktop process is
running. Neither uninstall touches the other root or `user-modules`.

## Desktop packaging

The Linux x64 package is built and layout-checked by `gate.sh` when Flutter is available. The
Windows package is built and installed in CI by `scripts/package-windows.ps1` and
`scripts/check-windows-package.ps1`; macOS remains unexercised. The Flutter project contains
`linux/`, `windows/` and `macos/` runners.

`.github/workflows/desktop-packaging.yml` is a manual workflow that builds the raw Windows and
macOS bundles on their native GitHub runners and uploads them. The Windows native workflow also
runs this through the installer package job; the raw workflow is not a release path.

## Linux x64 (verified)

```bash
cd rook/apps/desktop
flutter build linux --release
```

The bundle is `build/linux/x64/release/bundle/`; `scripts/desktop.sh` starts it with the local
daemon and the published `rl` modules.

## Windows (verified package path)

Run on a Windows host with the Visual Studio C++ workload, Inno Setup 6 and Flutter:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package-windows.ps1 -CompileInstaller
powershell -ExecutionPolicy Bypass -File scripts\check-windows-package.ps1 -InstallSmoke
```

The package layout is:

```text
artifacts\rook-win-x64\
  rook-launcher.exe
  bin\rl.exe
  bin\rl-complete.exe
  bin\rookd.exe
  bin\e_sqlite3.dll
  bin\libSkiaSharp.dll
  bin\modules\accounts\
  bin\modules\sharing\
  app\rook_desktop.exe
  app\data\...
  VERSION
  LICENSE
  LICENSES\
```

`rook-launcher.exe` is the stable per-user entry point. It starts the edge, waits for the token and
loopback port, starts the desktop, and stays alive until the desktop exits. The installer writes
the same tree to `%LOCALAPPDATA%\Programs\Rook`, keeps product state under `%LOCALAPPDATA%\rook`,
and keeps only small configuration under `%APPDATA%\rook`.

The installer is also the update package. It accepts `/WAITPID=<launcher-pid>` and `/RELAUNCH`:
`PrepareToInstall` waits for the launcher, runs `rook-launcher.exe --stop` to drain the edge and
operation daemon, replaces the installed tree, and `DeinitializeSetup` starts the new launcher when
`/RELAUNCH` is present. The launcher exports `ROOK_LAUNCHER_PID` and `ROOK_INSTALL_ROOT` to the
desktop so the in-app updater can construct the same command RainClash uses:

```text
Rook-Setup-<version>.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /WAITPID=<launcher-pid> /RELAUNCH
```

The updater may instead call `rook-launcher.exe --update <setup.exe>`; the launcher forwards the
parent pid, starts the installer and exits, leaving the installer to wait for the launcher/desktop
and relaunch. `check-windows-package.ps1 -InstallSmoke -UpdateSmoke` exercises the wait, backend
stop, relaunch and uninstall path.

Product state lives outside the install root, so an update does not rewrite the database, kernel
workspace or user modules. The installer does not run while a previous setup is active
(`SetupMutex`), and an uninstall runs `--stop` before removing files.

Signing is a separate release step: `-SigningCertificateThumbprint` signs and verifies every PE and
the installer with `signtool`; `-RequireSignature` refuses an unsigned package. A local package
built without a certificate is a development build, not a release.

## macOS (not exercised here)

Run on a macOS host with Xcode command-line tools:

```bash
cd rook/apps/desktop
flutter config --enable-macos-desktop
flutter build macos --release
```

The expected bundle is `build/macos/Build/Products/Release/rook_desktop.app`. Signing,
notarization and Keychain behavior are untested.

## Known gaps

- The Steam path fixtures cover Windows/macOS/macOS Application Support/Flatpak shapes, but not a
  real client on those platforms.
- Windows token/endpoint files rely on the per-user LocalAppData ACL; an explicit DACL and a
  second-local-user test are still open. Secret storage has no Windows DPAPI/Credential Manager
  backend yet.
- The desktop package step is skipped when `flutter` is absent, so a gate run on a Flutter-less host
  proves the CLI and not the desktop bundle.
- Release signatures authenticate the checksums, not the installer: the embedded public key is the
  anchor, so a replaced installer replaces the anchor. Authenticode is a separate release step.
- The Linux gate targets Linux x64; Windows has a separate package job and macOS has no automated
  package.
