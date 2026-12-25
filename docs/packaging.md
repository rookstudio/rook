Status: current · Owner: rook · Read next: [delivery.md](delivery.md), [releasing.md](releasing.md)

# Packaging

## CLI and module artifacts

`scripts/package-cli.sh` owns CLI packaging: cleans Release trees, publishes `rl` and `rl-complete`,
publishes bundled base modules, strips host-owned assemblies, packs the SDK feed and writes the
archive + checksum. `gate.sh` calls it after checks; `scripts/install-local.sh` calls it for a local
install, so both paths validate one artifact shape.

`./gate.sh` produces the game-free base:

- `artifacts/rl-linux-x64.tar.gz`: self-contained `rl`, native libraries beside it (`libSkiaSharp.so`, `libe_sqlite3.so`), `rl-complete`, `release-inventory.json`, `modules/library`, `library.local`, `sharing`, Linux-only `proton`, `sdk-feed/` (`Re.Module.Contracts`, `Re.Module.Sdk`, `Re.Module.Testing`), `catalog/v1/read-models/command-surface.json` help seed, and Linux x86-64 guest assets `native/rook-sandbox`, `sandbox/worker/Re.Sandbox.Worker`, `sandbox/module-worker/Re.Sandbox.ModuleWorker`, plus one shared runtime under `sandbox/host/fxr/<version>/libhostfxr.so` and `sandbox/shared/Microsoft.NETCore.App/<version>/`. Optional providers, `accounts` and games are separate registry packages. Native libraries stay beside the single-file host so passive commands do not create a hash directory under `$HOME/.net`.
- `artifacts/rl-linux-x64.tar.gz.sha256`: sibling digest; installers verify and fail closed (integrity checksum, not publisher signature).
- `artifacts/SHA256SUMS`, `artifacts/SHA256SUMS.sig`: release list plus detached ECDSA P-256 signature; gate writes the list and signs only when `RL_UPDATE_SIGNING_KEY` is set.

Sandbox workers are framework-dependent apphosts staged by `scripts/build-sandbox-worker.sh` and
`scripts/build-sandbox-module-worker.sh`; `scripts/build-sandbox-runtime.sh` stages their single
shared runtime, and the host sets `DOTNET_ROOT` to `<release-root>/sandbox`. The archive remains
self-contained and needs no system .NET.

Gate requirements: .NET 10 SDK, `jq`, `bc`, `strings` (binutils), `tar`, `sha256sum`, and network
once for the SDK consumer check. `rl --version` prints launcher version, `ModuleContract.Version`
(`5`) and bundled `Re.Module.Contracts` assembly version (`5.0.0.0`).

Official games are built by [rook-games](https://github.com/rookstudio/rook-games), not this gate;
its gate builds/tests each game, creates archives under `games/<id>/artifacts/` and regenerates the
child registry. The launcher gate never installs games.

`scripts/publish-modules.sh` selects bundled modules by manifest `kind`/`distribution`, rejects game
modules, and publishes `distribution: bundled` from `rook` and sibling `rook-modules` (`library`,
`library.local`, `sharing`, and `proton` only on Linux RID/platform); registry modules and other
platforms are skipped. Optional registry modules use `scripts/package-module.sh`; `library.import`,
`library.install`, `library.metadata` live under the `library` child registry. Each module is
published with manifest `version` as `-p:ModuleVersion`. Every packaged module on this line targets
host contract 5 (`Re.Module.Contracts` 0.1.0-pre, assembly 5.0.0.0, `minHostApi: 5`); another
contract major is refused before load.

Host-provided assemblies and native assets are stripped from every package: `ModulePackagingPolicy`,
`check-module-provenance.sh --strip` and `rl module pack` remove host contracts/platform libraries
(including `Re.Module.Contracts`, `Re.Module.Sdk`, `BouncyCastle.Cryptography`, `SharpCompress`,
`System.IO.Hashing`, `Re.GameKit`, `Re.Sharing`) and host-native SQLite/Skia assets at any depth,
including nested `runtimes/*/native` and `nativeassets` trees, plus PDB/XML docs; the host and guest
worker supply them. Provenance rescans and fails if any host-owned DLL or native asset remains.
Module-owned libraries (`Re.Steam`) stay; duplicate copies across modules must have identical bytes.

Module publishes are RID-specific (`linux-x64` default, or `RID`/`--rid`); `--portable` or
`RL_MODULE_PORTABLE=1` omits `--runtime` (opt-in, not release default). The dev staging build
(`workspace/build-dev.sh`) publishes modules, host and desktop for `linux-x64` (no all-RID
runtimes), suppresses debug symbols/docs, deletes PDB/XML and runs the same module strip.
With `RL_REQUIRE_SIGNED_MODULES=1`, base publish requires `RL_MODULE_SIGNING_KEY`. User installs
target `$XDG_DATA_HOME/rook/user-modules`, outside CLI/desktop roots.

Game/official-module packagers read `module.json` for publish properties and archive name
(`<id>-<version>.tar.gz`), and fail before build if the registry source entry under
`registries/<registry>/modules/` declares another version or `package.url` filename.
`build-registry.py` hashes the staged archive into `registry.json`; generated `artifacts/`,
`registry.json` and `packages/` stay gitignored.

## Official add-on packaging and inventory

Official registry add-ons are packaged per explicit RID; never include bundled base modules or
developer-only `registries/dev`. `rook-games/scripts/package-all.sh` packages each child registry;
launcher-owned modules (e.g. `accounts`) use `rook/scripts/package-module.sh`. Both strip
host-owned assemblies and sign v6 packages with the module key; `publish-modules.sh` stays
bundled-only for the host release inventory. Launcher orchestration:

```bash
ROOK_MODULES_ROOT=../rook-modules ./scripts/build-host-release-inventory.sh \
  --rid linux-x64 --out /secure/host-release-inventory.json
./scripts/update-anchor-public-key.sh > /secure/update-public.pem
RL_RELEASE_SIGNING=1 ./scripts/build-official-addons.sh --rid linux-x64 \
  --module-key /secure/module-private.pem \
  --registry-key /secure/registry-private.pem \
  --update-key /secure/update-private.pem \
  --update-public-key /secure/update-public.pem \
  --host-release /secure/host-release-inventory.json
```

Keys are explicit PEM paths; no private key is copied or printed into `artifacts/official-addons`.
Official module keys require `RL_RELEASE_SIGNING=1` outside GitHub Actions; drills use generated
keys. The build requires `rook-modules/scripts/build-net.sh --locked` and the Windows `cargo xwin
build --release --locked --manifest-path net/Cargo.toml --target x86_64-pc-windows-msvc` sidecars for
`netplay` (set `RL_NET_ALLOW_LINUX_ONLY=1` only for a deliberate dev package). A registry release
publishes archives staged in the tagged tree.

`build-official-addons.sh` validates key fingerprints against compiled module/update anchors (or
explicit public anchors for drills), runs `rl module registry check|verify` on generated schema-3
child registries/root index, extracts only exact allowlisted module directories
(`official-addons-allowlist.py`) after verifying child signatures, and builds/signs
`official-addons/<channel>/<rid>/inventory.v1.json` via `official-addons-inventory.sh` /
`Re.ReleaseInventory official-addons build|sign|verify` with pinned v6 verification. The inventory
binds `rid`, release/host contract and exact package/descriptor/file-tree digests; detached `.sig`
(and `.sig.next` during rotation) verifies against the update anchor and is published by
`rook-registry/scripts/release-registry.sh --official-addons`. Default feed:
`official-addons/stable/linux-x64/inventory.v1.json`; other RIDs use `--official-addons-rid` and
`RL_OFFICIAL_ADDONS_URL` with matching host release inventory.

## Authoring a module package

```bash
rl module check <module-dir> --tests --load
rl module pack <module-dir> --key publisher.pem
rl module verify <package.tar.gz> --trust-key publisher-public.pem --trust-mode pinned
```

`check` reads the manifest with the host reader, builds/tests and checks entry/dependency ABI.
`pack` publishes for the host RID, strips host-provided assemblies and host-native SQLite/Skia
assets recursively, writes `provenance.json`, signs v6 when a key is given, verifies staging and
writes `<id>-<version>.tar.gz` with sorted entries and epoch timestamps. `--portable`, `--rid`,
`--output`, `--from-publish` cover official-script cases.
`verify` inspects manifest, trust, ABI, entry metadata, dependencies and file tree without loading;
`--load` performs the same structural entry check and never executes module code.

Child-registry publication gate:

```bash
rl module registry check registries/acme --trust-key keys/acme-public.pem
```

Reads every `modules/*.json`, hashes the exact `package.url`, extracts with launcher limits, matches
id/version/kind/host API/`after`, inspects managed DLLs for contract major, rejects host-owned
assemblies, PDB/XML and unreferenced archives, verifies `provenance.json` and requires a signature
satisfying the key; never executes package code. Official `rook-registry` runs this with
`keys/official-module-public.pem` and `--require-all` before creating a tag, release or branch.

## Release checksums and signature

`scripts/release-checksums.sh artifacts` writes sorted `SHA256SUMS` (sha256sum format) for whichever
release archives exist; idempotent, and rewriting drops stale `SHA256SUMS.sig`/`.sig.next` because
signatures cover file bytes. `gate.sh` runs it after the last artifact step.

`scripts/sign-release.sh artifacts <ec-private-key.pem>` signs with `openssl dgst -sha256 -sign` to
raw DER `SHA256SUMS.sig`; refuses official keys outside GitHub Actions unless
`RL_RELEASE_SIGNING=1`, refuses missing sums and non-P-256 keys. The key stays on the publisher's
machine (gate reads `RL_UPDATE_SIGNING_KEY` only when set; never copies into `artifacts/`). For a
rotation release, `RL_UPDATE_PREVIOUS_SIGNING_KEY` gives old-signed `.sig` and new-signed `.sig.next`;
`build-update-manifest.sh` uses the same convention for `update.json.sig`/`.sig.next`.

Installer verifies `SHA256SUMS.sig` against the embedded update anchor in `scripts/install.sh` (and
`OfficialTrust`), then hashes the archive; bad signature or missing entry is fatal. Rotation keeps
primary old-signed and adds `.sig.next`; installers/launchers try primary then alternate over the
same bytes. Normal releases publish only `.sig`. This proves the digest came from a configured
release key, not from the download host, but does not prove who wrote install.sh (embedded key is
the anchor); verify/rebuild the installer through a separate channel. `RL_UPDATE_TRUST_KEY` swaps
the anchor for deployments; `RL_UPDATE_PREVIOUS_TRUST_KEY` accepts the old anchor during rotation.
Registry/module/revocation anchors use `RL_REGISTRY_TRUST_KEY`, `RL_MODULE_TRUST_KEY`/
`RL_MODULE_TRUST_KEYS`, `RL_REVOCATION_TRUST_KEY`.

`scripts/check-linux-package.sh` generates a throwaway P-256 key, signs a copy's `SHA256SUMS`,
installs with `RL_UPDATE_TRUST_KEY`, and requires a modified archive to be rejected before writes.

## Install layout

```text
$XDG_DATA_HOME/rook/
  cli/        # CLI binary + bundled modules (install.sh)
  user-modules/
```

Daemon state lives under `$XDG_RUNTIME_DIR/rook`: per-run `daemon.token` (`0600`, dir `0700`),
`daemon.pid`, startup lease and Unix socket. Windows `%LOCALAPPDATA%\rook\run` has loopback endpoint
+ pid. Token regenerates each start and is presented in the handshake.

`scripts/install.sh` replaces `cli` by staging/rename, links `~/.local/bin/rl`, verifies signed
`SHA256SUMS` or sibling `.sha256`. Uninstall removes only the CLI tree, links and completion cache;
product data and `user-modules` are preserved. A future desktop client uses `rook/app`.

## Windows CLI packaging

Run on Windows with Visual Studio C++ workload and Inno Setup 6:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package-windows.ps1 -CompileInstaller
powershell -ExecutionPolicy Bypass -File scripts\check-windows-package.ps1 -InstallSmoke -PathSmoke
```

Layout under `artifacts\rook-win-x64\`: `bin\rl.exe`, `bin\rl-complete.exe`, `bin\e_sqlite3.dll`,
`bin\libSkiaSharp.dll`, `bin\modules\library|library.local|sharing`, `VERSION`, `LICENSE`,
`LICENSES\`. Windows base omits `accounts` (registry-only) and Linux-only `proton`. The per-user
installer writes to `%LOCALAPPDATA%\Programs\Rook`, adds `bin\` to per-user `PATH` unless `/NOPATH`,
keeps product state under `%LOCALAPPDATA%\rook` and small config under `%APPDATA%\rook`. CLI
upgrades use `rl update apply`; state lives outside the install root. The installer does not run
while a previous setup is active (`SetupMutex`). Signing is a separate release step:
`-SigningCertificateThumbprint` signs/verifies every PE and the installer with `signtool`;
`-RequireSignature` refuses an unsigned package. A local package without a certificate is a
development build.

## Desktop client

`./workspace/with-build-lock.sh ./scripts/package-nightly.sh` builds the Linux x64 CLI release
and self-contained desktop together in `artifacts/rook-nightly-linux-x64.tar.gz` with a sibling
checksum. [Local Nightly installation](install.md#rook-nightly) keeps the desktop and CLI on
the same build. The archive is not an update artifact for `rl update desktop`.

## Known gaps

- Steam path fixtures cover Windows/macOS/macOS Application Support/Flatpak shapes, not real clients on those platforms.
- Windows token/endpoint files rely on the per-user LocalAppData ACL; an explicit DACL and second-local-user test are open. Secret storage has no Windows DPAPI/Credential Manager backend yet.
- Release signatures authenticate checksums, not the installer; a replaced installer replaces the anchor. Authenticode is a separate release step.
- Linux gate targets Linux x64; Windows has a separate package job and macOS has no automated package.
