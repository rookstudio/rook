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
  `modules/library`, `modules/library.local`, `modules/sharing` and the Linux-only
  `modules/proton`, `sdk-feed/` with the matching
  `Re.Module.Contracts`, `Re.Module.Sdk` and `Re.Module.Testing` packages, the release-owned
  `catalog/v1/read-models/command-surface.json` seed for first-run passive help, and the Linux
  x86-64 guest runtime assets: `native/rook-sandbox`, `sandbox/worker/Re.Sandbox.Worker` and
  `sandbox/module-worker/Re.Sandbox.ModuleWorker`. Optional providers, the `accounts`
  module and games are separate registry packages. Native libraries travel unextracted beside the
  single-file managed host so a passive command does not create a hash directory under
  `$HOME/.net`.
- `artifacts/rl-linux-x64.tar.gz.sha256`: the digest written beside the archive; installers verify
  it automatically and fail closed on a mismatch. This is an integrity checksum, not a publisher
  signature.
- `artifacts/SHA256SUMS` and `artifacts/SHA256SUMS.sig`: the release list covering
  `rl-linux-x64.tar.gz` (and any additional release archive present), plus its detached
  ECDSA P-256 signature. The gate always writes the list; it signs it only when
  `RL_UPDATE_SIGNING_KEY` names the private key.

The gate needs the .NET 10 SDK, `jq`, `bc`, `strings` (binutils), `tar`, `sha256sum` (coreutils)
and, on a first run, network access for the SDK package consumer check.

`rl --version` prints the launcher version, the module contract version (`ModuleContract.Version`,
currently `5`) and the bundled `Re.Module.Contracts` assembly version (`5.0.0.0`), so a deployed
binary states both sides of the module compatibility boundary without loading a module.

Official game packages are built by the sibling
[rook-games](https://github.com/rookstudio/rook-games) repository, not by this gate. Its
`gate.sh` builds each game, runs its tests, creates the module archive under
`games/<id>/artifacts/`, and regenerates the child registry. The launcher gate deliberately does
not install games, so a green launcher result proves the base and never depends on one game being
present.

`scripts/publish-modules.sh` selects bundled modules by the manifest's `kind` and `distribution`
and rejects game modules, so the base archive cannot grow a game by accident. It publishes
`distribution: bundled` modules from this repository and the sibling `rook-modules` checkout
(`library`, `library.local`, `sharing`, and `proton` only when the target RID/platform is Linux);
registry modules and bundled modules for another platform are skipped. Optional registry modules
in `rook-modules` are packaged with `scripts/package-module.sh`; `library.import`, `library.install`
and `library.metadata` are published under the `library` child registry. It publishes each module with the
manifest's `version` passed as `-p:ModuleVersion`, so the module assembly and the manifest describe the
same release; an explicit `AssemblyVersion` on a shared contract assembly is not overridden by the
publish command. Every packaged module on this release line
is built against host contract 5 (`Re.Module.Contracts` package 0.1.0-pre, assembly 5.0.0.0) and
declares `minHostApi: 5`; a module built against another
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
the CLI install root and any separate desktop bundle root.

The game and official-module packagers also read the version from `module.json` for the publish
properties and the archive name (`<id>-<version>.tar.gz`), and fail before building when the
registry source entry under `registries/<registry>/modules/` declares a different version or
points its `package.url` at another filename. `build-registry.py` then hashes the staged archive
into `registry.json`. Generated `artifacts/`, `registry.json` and `packages/` outputs remain
ignored by Git.

## Official add-on packaging and inventory

Official registry add-ons are packaged per explicit RID and never include bundled base modules or
the developer-only `registries/dev` source. `rook-games/scripts/package-all.sh` packages every
child registry under each game, and launcher-owned registry modules (for example `accounts`) use
`rook/scripts/package-module.sh`; both strip host-owned assemblies and sign version-6 packages
with the module key, while `scripts/publish-modules.sh` remains bundled-only for the host release
inventory. The launcher orchestration is:

```bash
# Build the protected host release inventory over the bundled base modules for the RID.
ROOK_MODULES_ROOT=../rook-modules ./scripts/build-host-release-inventory.sh \
  --rid linux-x64 --out /secure/host-release-inventory.json

# Package, stage, sign and verify every official registry add-on and its update-key snapshot.
# Keys are explicit PEM paths; no private key is copied or printed into artifacts/official-addons.
# Extract the compiled update public anchor, then use explicit key paths for the build.
# Official module keys require RL_RELEASE_SIGNING=1 outside GitHub Actions; drills use a generated key.
./scripts/update-anchor-public-key.sh > /secure/update-public.pem
RL_RELEASE_SIGNING=1 ./scripts/build-official-addons.sh --rid linux-x64 \
  --module-key /secure/module-private.pem \
  --registry-key /secure/registry-private.pem \
  --update-key /secure/update-private.pem \
  --update-public-key /secure/update-public.pem \
  --host-release /secure/host-release-inventory.json
```

The official build requires both `rook-modules/scripts/build-net.sh --locked` and the Windows
`cargo xwin build --release --locked --manifest-path net/Cargo.toml --target
x86_64-pc-windows-msvc` sidecars for `netplay` before staging archives (set
`RL_NET_ALLOW_LINUX_ONLY=1` only for a deliberate development package). A registry release
publishes the archives already staged in the tagged tree. `build-official-addons.sh`
validates the key fingerprints against the compiled module/update
anchors (or explicit public anchors for drills), runs the native `rl module registry check` and
`rl module registry verify` gates on the generated schema-3 child registries and root index,
extracts only the exact allowlisted module directories (`official-addons-allowlist.py`) after
verifying child registry signatures, and
builds/signs `official-addons/<channel>/<rid>/inventory.v1.json` through
`scripts/official-addons-inventory.sh` / `Re.ReleaseInventory official-addons build|sign|verify`
with pinned signature-version-6 package verification.
The inventory binds `rid`, release/host contract and exact package/descriptor/file-tree digests;
the detached `.sig` (and `.sig.next` during update-anchor rotation) verifies against the update
anchor and is published by `rook-registry/scripts/release-registry.sh --official-addons`. The
default feed is `official-addons/stable/linux-x64/inventory.v1.json` for `linux-x64`; other RIDs
publish and select their per-RID path via `RL_OFFICIAL_ADDONS_URL` and pass the matching
`--official-addons-rid` and host release inventory to the release.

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

The installer verifies `SHA256SUMS.sig` against the official public key embedded in
`scripts/install.sh` (the update anchor embedded in `OfficialTrust`) before trusting any digest in
`SHA256SUMS`, and then hashes the archive itself. A bad signature or an archive missing from the list is fatal. A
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
  user-modules/
```

Runtime daemon state lives outside that tree under `$XDG_RUNTIME_DIR/rook`: the per-run
`daemon.token` (`0600`, directory `0700`), the daemon's `daemon.pid`, startup lease and Unix
socket. On Windows `%LOCALAPPDATA%\rook\run` holds the loopback endpoint record and pid. The token
is regenerated on each daemon start and is presented in the connection handshake.

`scripts/install.sh` replaces `cli` by staging and rename, links `~/.local/bin/rl`, and verifies
signed `SHA256SUMS` or an archive's sibling `.sha256` when one is given. Uninstall removes only the
CLI tree, its links and the completion cache; product data and `user-modules` are preserved. A
future separate desktop client will use its own `rook/app` root.

## Windows CLI packaging

Run on a Windows host with the Visual Studio C++ workload and Inno Setup 6:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package-windows.ps1 -CompileInstaller
powershell -ExecutionPolicy Bypass -File scripts\check-windows-package.ps1 -InstallSmoke -PathSmoke
```

The package layout is:

```text
artifacts\rook-win-x64\
  bin\rl.exe
  bin\rl-complete.exe
  bin\e_sqlite3.dll
  bin\libSkiaSharp.dll
  bin\modules\library\
  bin\modules\library.local\
  bin\modules\sharing\
  VERSION
  LICENSE
  LICENSES\
```

The Windows base omits the `accounts` module (registry-only) and the Linux-only `proton` module.
The installer writes the same tree to `%LOCALAPPDATA%\Programs\Rook`, adds `bin\` to the per-user
`PATH` unless `/NOPATH` is passed, and keeps product state under `%LOCALAPPDATA%\rook` with only
small configuration under `%APPDATA%\rook`. CLI upgrades use `rl update apply`, not the installer.
Product state lives outside the install root, so an update does not rewrite the database, kernel
workspace or user modules. The installer does not run while a previous setup is active
(`SetupMutex`).

Signing is a separate release step: `-SigningCertificateThumbprint` signs and verifies every PE and
the installer with `signtool`; `-RequireSignature` refuses an unsigned package. A local package
built without a certificate is a development build, not a release.

## Desktop client (not packaged here yet)

No desktop client is packaged in this repository. The typed daemon protocol and `Re.Daemon.Client`
are ready for a separate C# desktop client; Linux/Windows/macOS desktop packaging and desktop
update artifacts will be added with that client. `rl update desktop` commands target a separate
`rook/app` root when such a bundle is installed.

## Known gaps

- The Steam path fixtures cover Windows/macOS/macOS Application Support/Flatpak shapes, but not a
  real client on those platforms.
- Windows token/endpoint files rely on the per-user LocalAppData ACL; an explicit DACL and a
  second-local-user test are still open. Secret storage has no Windows DPAPI/Credential Manager
  backend yet.
- Release signatures authenticate the checksums, not the installer: the embedded public key is the
  anchor, so a replaced installer replaces the anchor. Authenticode is a separate release step.
- The Linux gate targets Linux x64; Windows has a separate package job and macOS has no automated
  package.
