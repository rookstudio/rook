# Install and first launch on Linux

Status: current · Owner: rook · Read next: [runbook.md](runbook.md)

> **No supported public release exists yet.** Build the source launcher using the layout in
> [`../CONTRIBUTING.md`](../CONTRIBUTING.md) and the `Build from source` section of
> [`../README.md`](../README.md#build-from-source). Only the source contract-5 line is supported.

A release tarball is a self-contained Linux x86-64 archive containing `rl`, its native libraries
(`libSkiaSharp.so`, `libe_sqlite3.so`) beside it, `rl-complete`, `release-inventory.json`, its
bundled `modules/` — `library`, `library.local`, `sharing` and the Linux-only `proton` —
`sdk-feed/`, the passive help seed `catalog/v1/read-models/command-surface.json`, and the
Linux x86-64 guest runtime assets: the `native/rook-sandbox` helper and the
`sandbox/worker/Re.Sandbox.Worker` and `sandbox/module-worker/Re.Sandbox.ModuleWorker`
bootstraps. Games, the optional `accounts` module, account providers
and other registry modules are separate packages and are not in the launcher archive. No system
.NET runtime is required.

The CLI is the primary and supported interface. An in-tree Avalonia desktop client lives under
`apps/desktop/` and consumes the same typed daemon API; it is runnable from source, but no desktop
client is packaged or installed by the CLI installer yet.

Platform policy: Linux x86-64 is the supported and gated distribution target. Windows now has a
native loopback daemon endpoint, detached `rl daemon start`, native `rl` builds, a full native test
suite and a per-user CLI installer built from source. A signed public Windows release and a full
live game journey are still open; treat a local Windows package as a development build until the
release pipeline signs it. macOS has a native Apple-silicon CLI build and detached daemon smoke
workflow, but no signed bundle or live game check. The Unix-only installer, tar layout and
`0600`/`0700` rules below do not describe a Windows install.

## From a source checkout

`scripts/install-local.sh` is the developer install path. It packages the current checkout with the
same script the gate uses, verifies the sibling `.sha256`, and installs the CLI tree and
`~/.local/bin/rl` exactly like a release:

```bash
scripts/install-local.sh
scripts/install-local.sh --completion bash
```

`scripts/package-cli.sh` performs only the packaging half and leaves
`artifacts/rl-linux-x64.tar.gz` plus its checksum; `gate.sh` calls it after its checks. To reinstall
an archive the gate already produced without rebuilding:

```bash
scripts/install-local.sh --archive artifacts/rl-linux-x64.tar.gz
```

Assemble a development profile from locally built modules as well:

```bash
(cd ../rook-modules && scripts/package-module.sh)
(cd ../rook-games && ./gate.sh --game drg)
scripts/install-local.sh --with-modules
```

`--with-modules` reads `artifacts/modules/*.tar.gz` from sibling `rook-games`/`rook-modules`
checkouts, picks the newest package per module id, skips ids already bundled in the base archive,
and installs the rest with `rl module install --replace`. A package is otherwise installed by path:

```bash
rl module install ../rook-games/games/drg/artifacts/modules/drg-0.1.0-pre.tar.gz --replace
```

The local installer refreshes the completion script for the current shell (`zsh`, `bash`, `fish` or
PowerShell) by default; pass `--completion none` to skip it. An older completion generated before
the AOT frontend called the live CLI on every Tab; regenerating it makes completion answer from the
snapshot in milliseconds.

## Windows package

Build the per-user package and installer from a Windows checkout:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package-windows.ps1 -CompileInstaller
powershell -ExecutionPolicy Bypass -File scripts\check-windows-package.ps1 -InstallSmoke
```

The package is staged under `artifacts\rook-win-x64` and archived as
`artifacts\rook-win-x64.zip`; Inno Setup writes `artifacts\Rook-Setup-<version>.exe`. Its base
`modules\` directory carries `library`, `library.local` and `sharing`; the Linux-only `proton`
module is omitted by its platform declaration. The installer is per-user
(`PrivilegesRequired=lowest`), so neither install nor update needs UAC:

| Path | Contents |
|---|---|
| `%LOCALAPPDATA%\Programs\Rook\bin` | `rl.exe`, `rl-complete.exe`, `e_sqlite3.dll`, `libSkiaSharp.dll`, base `modules\` |
| `%LOCALAPPDATA%\rook` | durable state, kernel workspace, cache and runtime |
| `%LOCALAPPDATA%\rook\run` | loopback endpoint record and daemon pid |
| `%APPDATA%\rook` | small configuration only; binaries and runtime never roam |

This Windows layout is new for the per-user package. A pre-release profile created under the old
roaming data root (`%APPDATA%\rook`) is not migrated automatically; use a fresh profile or import
the old root explicitly with `rl profile import --from <old-root>` (see
[Importing an older launcher root](#importing-an-older-launcher-root)).

`rl.exe` is added to the per-user `PATH`, so the CLI is available after a new terminal; start the
background daemon with `rl daemon start`. CLI upgrades use `rl update apply` against the signed
manifest, not the installer. Product state lives outside the install root, so an upgrade never
rewrites it.

`scripts/check-windows-package.ps1 -InstallSmoke` verifies the silent install and uninstall on a
temporary per-user tree.

Signing is explicit and release-only:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package-windows.ps1 `
  -CompileInstaller -RequireInstaller `
  -SigningCertificateThumbprint <sha1> -RequireSignature
```

The signing script uses `signtool` from the Windows SDK, timestamps every PE, and verifies the
Authenticode status before the package is published. The certificate private key must stay in the
protected release environment, never in the repository or an artifacts directory.

A Windows development build without the installer uses the same project graph:

```powershell
dotnet build src/Re.Cli.App/Re.Cli.App.csproj -c Release -r win-x64 --self-contained false
```

The native test suite and AOT completion frontend are run by
`.github/workflows/windows.yml`.

The Windows daemon publishes `%LOCALAPPDATA%\rook\run\daemon.endpoint` (loopback port plus a per-run
token) instead of a Unix socket for the typed client and daemon. `ROOK_RL_DAEMON_SOCKET` overrides
the record path.

On Unix, the CLI installs under the XDG data directory; a future desktop client will use a
separate `rook/app` root and share product state without writing the CLI tree:

| Install | Root |
|---|---|
| CLI (`rl` plus bundled `modules/` and `sdk-feed/`) | `${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli` |

## Importing an older launcher root

No startup path scans for or migrates an older root. Name it explicitly:

```bash
rl profile import --from /path/to/old-root [--backup-out DIR] [--yes]
```

Without `--yes` the command only inspects the source, detected files, database schema and planned
backup. With `--yes` it writes a deterministic `tar.gz` backup with a SHA-256 sidecar, verifies the
archive before touching the target, refuses a non-empty active profile, and stages the imported
data. A legacy database must be schema 1 or a compatible schema 0 (upgraded only in staging); it is
placed as `product.db.restore` for adoption on the next launcher start. The old tree is never
modified. Newer or corrupt databases, overlapping roots and unsafe paths are refused before any
target write.

## Requirements

Installing an archive needs only:

- Linux x86-64 with `tar`;
- `curl` to download the release files;
- `sha256sum` (coreutils) for checksum verification, and `openssl` when the archive ships a
  `SHA256SUMS.sig`;
- `~/.local/bin` on `PATH` for the `rl` symlink.

Building from source and running `./gate.sh` additionally need:

- the .NET 10 SDK, `jq`, `bc`, `strings` (binutils) and `tar`;
- network access once for the SDK package consumer check (`scripts/check-sdk-consumer.sh`).

At runtime:

- A Java runtime for Minecraft. `rl` can install a managed runtime, or use one found through
  `JAVA_HOME`/`PATH`; `rl minecraft java doctor` reports what it sees.
- Online Microsoft or Ely.by accounts need network access and a working Secret Service
  (`secret-tool`). Offline accounts need neither.
- A graphical session for Minecraft itself. Sunrise is also a graphical client.

## Checksums and release signatures

`./gate.sh` writes `artifacts/rl-linux-x64.tar.gz.sha256` beside the archive. Pass the archive and
let the installer find its sibling:

```bash
scripts/install.sh artifacts/rl-linux-x64.tar.gz
```

A published release instead ships `SHA256SUMS`, a `sha256sum`-format list of the release archives,
and `SHA256SUMS.sig`, its ECDSA P-256 signature. Publishers regenerate the list and sign it after
the last artifact is built:

```bash
scripts/release-checksums.sh artifacts
RL_RELEASE_SIGNING=1 scripts/sign-release.sh artifacts ~/keys/release-ec-private.pem
```

When an archive sits beside `SHA256SUMS` **and** `SHA256SUMS.sig`, the installer first verifies the
signature against the official public key embedded in `install.sh`, then verifies
the archive digest that `SHA256SUMS` records for it. A bad signature is fatal, and so is a sums file
that has no entry for the archive. `SHA256SUMS` without a signature is used as a plain checksum with
a warning; a lone `<archive>.sha256` is handled exactly as before.

The signature proves that whoever wrote `SHA256SUMS` holds the release private key, so a digest in
it was not produced by the host that served the archive. It binds the archive only through the digest
line, so the signed sums must name the file being installed. What it does not prove is who wrote
`install.sh`: the embedded public key is the anchor, and replacing the installer replaces the anchor.
Verify the installer binary itself through a second channel (or rebuild it from this source) when
that trust matters. A deployment that publishes its own release replaces the anchor with
`RL_UPDATE_TRUST_KEY=/path/to/public.pem` and can accept the old key during a rotation window with
`RL_UPDATE_PREVIOUS_TRUST_KEY=/path/to/old-public.pem`. A rotation release also publishes
`SHA256SUMS.sig.next` signed by the replacement key; the installer tries the primary `.sig` and
then `.sig.next` with every configured anchor. The registry, module and revocation anchors are
replaced independently by `RL_REGISTRY_TRUST_KEY`, `RL_MODULE_TRUST_KEY`/`RL_MODULE_TRUST_KEYS` and
`RL_REVOCATION_TRUST_KEY`. The default official add-on feed is the `stable` `linux-x64` snapshot at
`https://raw.githubusercontent.com/rookstudio/rook-registry/registry/official-addons/stable/linux-x64/inventory.v1.json`;
other platforms or channels set `RL_OFFICIAL_ADDONS_URL` to the published per-RID
`official-addons/<channel>/<rid>/inventory.v1.json` URL.

The installer verifies `<archive>.sha256` when it exists and **fails closed** on a mismatch. To pin
a digest explicitly, or to state that verification is deliberately skipped:

```bash
scripts/install.sh --sha256 <64 hex chars> path/to/rl-linux-x64.tar.gz
scripts/install.sh --no-verify path/to/rl-linux-x64.tar.gz
```

With no checksum file and no flag, the installer warns that the archive is unverified and continues.
`--sha256` and `--no-verify` are mutually exclusive, and `--sha256` replaces the checksum source
without consulting `SHA256SUMS` or its signature.

## Install from a release

Download the archive, checksum list and signature from the latest release, then use the installer
from the matching release tag. The release archive contains `rl`, `rl-complete`, `libSkiaSharp.so`,
`libe_sqlite3.so`, `release-inventory.json`, `modules/`, `sdk-feed/`, `catalog/`, `native/rook-sandbox`,
`sandbox/worker/Re.Sandbox.Worker` and `sandbox/module-worker/Re.Sandbox.ModuleWorker`, not the installer:

```bash
base=https://github.com/rookstudio/rook/releases/latest/download
curl -fLO "$base/rl-linux-x64.tar.gz"
curl -fLO "$base/SHA256SUMS"
curl -fLO "$base/SHA256SUMS.sig"
sha256sum --ignore-missing -c SHA256SUMS

# Replace <release-tag> with the tag of the release you downloaded.
tag=<release-tag>
curl -fLO "https://raw.githubusercontent.com/rookstudio/rook/$tag/scripts/install.sh"
chmod +x install.sh
./install.sh rl-linux-x64.tar.gz
```

The installer verifies `SHA256SUMS.sig` against the embedded release key and installs the CLI
under `${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli`, replacing the previous tree by staging and
rename, and links `~/.local/bin/rl` to `cli/rl`. This is a fresh install; use `rl update apply` for
upgrades.

Optional shell completion:

```bash
./install.sh --completion bash rl-linux-x64.tar.gz
./install.sh --completion zsh  rl-linux-x64.tar.gz
./install.sh --completion fish rl-linux-x64.tar.gz
./install.sh --completion powershell rl-linux-x64.tar.gz
```

Bash, zsh, fish and PowerShell use the AOT `rl-complete` frontend where the shell script supports a
frontend call: the first live Tab writes a completion snapshot, and later Tabs answer from it in a
few milliseconds. The generated script contains no absolute cache path, so `XDG_CACHE_HOME`,
`RL_PORTABLE_ROOT` and a portable marker carry the cache with the profile. The fish and PowerShell
scripts remain marked preview until they are exercised in CI on those shells.

Inspect or rebuild the cache explicitly:

```bash
rl cache status
rl cache refresh
rl cache refresh --force
```

A module add/remove/update, a trust-mode change, or a profile switch invalidates the snapshot; the
next live Tab or `rl cache refresh` rebuilds it. The snapshot is under
`${XDG_CACHE_HOME:-$HOME/.cache}/rook/completion.json` (or the portable cache root). It is
rebuildable and safe to delete.

Without the installer, verify at least the archive digest and extract into the same tree the
installer and `rl update apply` manage:

```bash
sha256sum --ignore-missing -c SHA256SUMS
cli_root="${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli"
mkdir -p "$cli_root" "$HOME/.local/bin"
tar -xzf rl-linux-x64.tar.gz -C "$cli_root"
ln -sfn "$cli_root/rl" "$HOME/.local/bin/rl"
ln -sfn "$cli_root/rl-complete" "$HOME/.local/bin/rl-complete"
export PATH="$HOME/.local/bin:$PATH"
```

The manual path does not check `SHA256SUMS.sig`; the installer does. Keep the native libraries,
bundled `modules/`, `sdk-feed/`, `catalog/`, `native/rook-sandbox` and `sandbox/` beside the
executable; a copied lone binary is not a complete install. `rl` discovers those modules relative
to the executable's real path, so a symlink is safe.
Game modules are installed separately into `$XDG_DATA_HOME/rook/user-modules`; that directory
lives outside both install roots and survives reinstall and upgrade.

```bash
rl module install path/to/minecraft-0.1.0-pre.tar.gz
rl status
```

## Updates

The installed CLI checks the signed stable manifest at
`https://github.com/rookstudio/rook/releases/latest/download/update.json` by default:

```bash
rl update check
rl update apply
rl update apply --repair   # reinstall the same signed release
```

`update apply` downloads the archive named by the signed manifest and verifies the archive digest
in the manifest, the signed `SHA256SUMS` and its detached signature. It extracts into a staging
tree beside the CLI root, runs the staged `rl --version` once, and swaps the directory atomically.
The replaced tree is kept as `cli.previous`; `rl update rollback` restores it and keeps the replaced
tree as `cli.failed-<id>` for diagnosis. A validly signed manifest whose version is not newer than
the running launcher is refused; `--repair` is the explicit same-version reinstall.

The running process keeps its old image; restart the CLI afterwards. The same signed manifest may
name a desktop bundle for a future separate C# desktop client. Those commands target the separate
`rook/app` root and never touch `rook/cli` or user modules:

```bash
rl update desktop check
rl update desktop apply
rl update desktop rollback
```

No desktop client or desktop installer is packaged in this tree yet. A running daemon
that is idle is stopped and started from the new tree automatically. A daemon with active
operations, or the daemon hosting the update command itself, is left running and the result says
"restart deferred". `rl daemon status` also reports the daemon's version and wire protocol and
prints a `Skew` field when they no longer match the launcher; direct commands refuse a daemon from
another protocol generation. A missing manifest is reported as "not configured" and nothing
changes; a present but invalid signature, digest, archive or staged binary fails closed before the
swap. Set `updates.manifest` or `RL_UPDATE_MANIFEST` to a local path or another HTTPS source for a
staging or community channel.

## Desktop client

The Avalonia desktop client is in `apps/desktop/Rook.Desktop.App` with its toolkit-neutral core in
`apps/desktop/Rook.Desktop.Core`. It is runnable from source (`rl daemon start`, then
`dotnet run --project apps/desktop/Rook.Desktop.App -c Release`; `--profile PATH` and `--root PATH`
are accepted). It is **not packaged** in this tree: the signed desktop bundle and `rl update desktop`
archive flow remain future work. The typed daemon protocol and `Re.Daemon.Client` are the transport
for both the desktop client and other clients. The daemon client authenticates its handshake with
the daemon's per-run token. On Unix the
endpoint is `$XDG_RUNTIME_DIR/rook/daemon.sock` with `daemon.token` beside it (or under
`$XDG_DATA_HOME/rook/run` when no runtime dir exists); `ROOK_RL_DAEMON_SOCKET` overrides the
endpoint path. Start the daemon with `rl daemon start` before connecting. The token is `0600` in a
`0700` directory and is regenerated on every daemon start.

## First launch

From an empty profile, run `rl` and follow **Next** to the registry. Choose an offer by ID and
install it, then check the next action for each game:

```bash
rl module registry list
rl module registry install minecraft
rl status
```

Each game in `rl status` has a short reason and its next action. `rl module list` shows what's
installed; `rl module list --details` shows the manifest and file locations.

For Minecraft the shortest path is:

```bash
rl account login-capability minecraft:java-session
rl minecraft play
```

Minecraft game files may only be downloaded for a Microsoft account that owns Minecraft: Java
Edition; the guided run never creates an offline account. Without a licensed account the official
demo is the account-free path:

```bash
rl minecraft play --demo
```

The guided run asks for the missing pieces (Minecraft version and loader), shows the hosts and size
before downloading, and asks before starting the game. Flags answer the same questions without a
prompt; `--yes` takes the recommended release and vanilla. Non-interactive scripts use explicit
consent:

```bash
rl minecraft play Main --yes
```

`--yes` consents to the declared download sources and to starting the game. To keep the two
decisions separate:

```bash
rl minecraft play --allow-sources all --allow-launch
```

The equivalent explicit path remains available:

```bash
rl account login-capability minecraft:java-session
rl account use NAME --for minecraft
rl minecraft instance create Main --game-version 1.21.1
rl minecraft instance install main --allow-sources all
rl minecraft instance launch main --allow-launch
```

## Where state lives

| What | Default |
|---|---|
| CLI tree (binary and bundled modules) | `$XDG_DATA_HOME/rook/cli` or `~/.local/share/rook/cli` |
| Desktop bundle (when a separate client is installed) | `$XDG_DATA_HOME/rook/app` or `~/.local/share/rook/app` |
| Product database, instances, accounts | `$XDG_DATA_HOME/rook` or `~/.local/share/rook` |
| User-installed game modules | `$XDG_DATA_HOME/rook/user-modules` |
| Kernel workspace and content store | inside the product data directory |
| Configuration and selected game | `$XDG_CONFIG_HOME/rook` or `~/.config/rook` |
| Download and metadata cache | `$XDG_CACHE_HOME/rook` or `~/.cache/rook` |
| Daemon socket and pid | `$XDG_RUNTIME_DIR/rook` |
| Daemon token | `$XDG_RUNTIME_DIR/rook/daemon.token` (then `$XDG_STATE_HOME`/`$HOME/.local/state` when unset) |

`RL_KERNEL_STORE_ROOTS` optionally adds content-store roots after the primary, as an OS path list
(`:` on Unix, `;` on Windows). Lookup and materialization use the first root holding a blob;
admission prefers a root below its configured target and otherwise chooses the root with the most
free space. `rl storage usage|verify` audits all roots and shows each root's addressed bytes.

`RL_KERNEL_STORE_CAPACITY` sets soft byte targets for configured roots, as the same OS path list
with `ROOT=SIZE` entries (`1KiB`, `10GiB`, exact bytes). A target is a placement preference, not a
write quota: admission fills roots below their targets first and falls back to free space when
they are full. `rl storage rebalance` plans which blobs to move out of every over-target root into
roots with room; `--yes` performs the verified moves. It is not a background process, and a root
without a target is never drained. Both variables are read when the process starts.

Online credentials are never stored in the database; they live in Secret Service behind opaque
references. An unavailable or locked vault is a named failure, not a plaintext fallback.

## Remove

Remove the CLI (binary tree and `~/.local/bin/rl`), keeping a separate desktop bundle (if any) and
product state:

```bash
scripts/install.sh --uninstall
```

To delete all product state as well:

```bash
rm -rf "${XDG_DATA_HOME:-$HOME/.local/share}/rook"
rm -rf "${XDG_CONFIG_HOME:-$HOME/.config}/rook"
rm -rf "${XDG_CACHE_HOME:-$HOME/.cache/rook}"
```

Removing the data directory also removes installed instances and the shared content store. Remove
individual instances with `rl minecraft instance delete NAME --yes` when their user data should go
first.
