# Install and first launch on Linux

The supported product is a self-contained Linux x86-64 tarball containing `rl` and its platform
`modules/` directory. Games are separate module packages and are not in the launcher archive. No
system .NET runtime is required.

The CLI is the primary and supported interface. The desktop shell is an early test surface over the
same daemon and product state, not a finished GUI.

Platform policy: Linux x86-64 is the supported and gated distribution target. Windows now has a
native loopback daemon endpoint, detached `rl daemon start`, native `rl`/`rookd` builds and a
Windows desktop build workflow; there is no signed Windows installer yet, so a Windows source build
is a development path, not a distribution claim. macOS has a native Apple-silicon CLI/daemon build
and smoke workflow, but no signed bundle, desktop startup or live game check; treat it as
experimental. The Unix-only installer, tar layout and `0600`/`0700` rules below do not describe a
Windows install.

A Windows development build uses the same project graph without the Unix installer:

```powershell
dotnet build src/Re.Cli.App/Re.Cli.App.csproj -c Release -r win-x64 --self-contained false
cargo build --release --manifest-path daemon/Cargo.toml
scripts\desktop.ps1
```

The native test suite, AOT completion frontend, `cargo test`, desktop analyze/unit tests and the
real daemon↔edge↔Flutter contract are run by `.github/workflows/windows.yml`. Run the desktop
contract locally with `powershell -ExecutionPolicy Bypass -File scripts\check-desktop-daemon.ps1`.

The Windows daemon publishes `%APPDATA%\rook\run\daemon.endpoint` (loopback port plus a per-run
token) instead of a Unix socket; `rookd` consumes that record. `ROOK_RL_DAEMON_SOCKET` overrides the
record path.

The CLI and the desktop app use separate install roots under the same XDG data directory:

| Install | Root |
|---|---|
| CLI (`rl` plus its bundled `modules/`) | `${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli` |
| Desktop bundle | `${XDG_DATA_HOME:-$HOME/.local/share}/rook/app` |

They share product state, never each other's files.

## Requirements

Installing an archive needs only:

- Linux x86-64 with `tar`;
- `curl` to download the release files;
- `sha256sum` (coreutils) for checksum verification, and `openssl` when the archive ships a
  `SHA256SUMS.sig`;
- `~/.local/bin` on `PATH` for the `rl` symlink.

Building from source and running `./gate.sh` additionally need:

- the .NET 10 SDK, `cargo` (Rust toolchain) for the daemon, `jq`, `bc`, `strings` (binutils) and
  `tar`;
- `protobuf-compiler`;
- network access once for the SDK package consumer check (`scripts/check-sdk-consumer.sh`);
- optionally Flutter for the desktop package check, and an X11/Wayland session to run the app.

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
signature against the official public key embedded in `install.sh`/`install-desktop.sh`, then verifies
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
`RL_REVOCATION_TRUST_KEY`.

The installer verifies `<archive>.sha256` when it exists and **fails closed** on a mismatch. To pin
a digest explicitly, or to state that verification is deliberately skipped:

```bash
scripts/install.sh --sha256 <64 hex chars> path/to/rl-linux-x64.tar.gz
scripts/install.sh --no-verify path/to/rl-linux-x64.tar.gz
```

With no checksum file and no flag, the installer warns that the archive is unverified and continues.
`--sha256` and `--no-verify` are mutually exclusive, and `--sha256` replaces the checksum source
without consulting `SHA256SUMS` or its signature.

## Install

Download the archive, checksum list and signature from the latest release, then use the installer
from the matching release tag. The release archive contains `rl`, `rl-complete` and `modules/`, not the installer:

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

The manual path does not check `SHA256SUMS.sig`; the installer does. Keep the bundled `modules/`
beside the executable. `rl` discovers those modules relative to the
executable's real path, so a symlink is safe but a copied lone binary is not a complete install.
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

The running process keeps its old image; restart the CLI or desktop afterwards. The same signed
manifest may name the desktop archive; update that separate root with:

```bash
rl update desktop check
rl update desktop apply
rl update desktop rollback
rl update desktop apply --stage   # in-app path: run.sh swaps on next launch
```

Quit the desktop shell first. The command verifies the desktop archive against the signed sums and
manifest, checks its `VERSION`/`run.sh`, and swaps `rook/app` journaled, retaining `app.previous`.
It never touches `rook/cli` or user modules. A running daemon
that is idle is stopped and started from the new tree automatically. A daemon with active
operations, or the daemon hosting the update command itself, is left running and the result says
"restart deferred". `rl daemon status` also reports the daemon's version and wire protocol and
prints a `Skew` field when they no longer match the launcher; direct commands refuse a daemon from
another protocol generation. A missing manifest is reported as "not configured" and nothing
changes; a present but invalid signature, digest, archive or staged binary fails closed before the
swap. Set `updates.manifest` or `RL_UPDATE_MANIFEST` to a local path or another HTTPS source for a
staging or community channel.

## Desktop app

The desktop bundle is installed separately and only owns `rook/app` (the one-time installer is
still the way to create the desktop entry and icon):

```bash
./scripts/install-desktop.sh artifacts/rook-desktop-linux-x64
```

It verifies a tarball against signed `SHA256SUMS`/`SHA256SUMS.sig` or a sibling `.sha256` when
given an archive (`--sha256`/`--no-verify` work as for the CLI), replaces `app` by staging and
rename, and refuses while
`$XDG_DATA_HOME/rook/app/rook_desktop` is running. It writes the desktop entry and icon
under `$XDG_DATA_HOME/applications` and `$XDG_DATA_HOME/icons`. `--uninstall` removes only those
three things; the CLI tree, product data and user game modules are preserved.

The client authenticates every RPC with the daemon's per-run token. It reads the first readable
file of `ROOKD_TOKEN_FILE`, `$XDG_RUNTIME_DIR/rook/daemon.token`,
`$XDG_STATE_HOME/rook/daemon.token` and `$HOME/.local/state/rook/daemon.token`, and
reports `DAEMON_TOKEN_MISSING` when none exists. Start the daemon before the app (`run.sh` does) or
point both at the same `ROOKD_TOKEN_FILE`. The token is `0600` in a `0700` directory and is
regenerated on every daemon start.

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
rl minecraft play
```

It asks for the missing pieces (offline player name, Minecraft version and loader), shows the
hosts and size before downloading, and asks before starting the game. Flags answer the same
questions without a prompt; `--yes` takes the recommended release and vanilla. Non-interactive
scripts use explicit consent:

```bash
rl minecraft play Main --offline-name Steve --yes
```

`--yes` consents to the declared download sources and to starting the game. To keep the two
decisions separate:

```bash
rl minecraft play --allow-sources all --allow-launch
```

The equivalent explicit path remains available:

```bash
rl account login offline --name Steve
rl minecraft instance create Main --game-version 1.21.1
rl minecraft instance install main --allow-sources all
rl minecraft instance launch main --allow-launch
```

## Where state lives

| What | Default |
|---|---|
| CLI tree (binary and bundled modules) | `$XDG_DATA_HOME/rook/cli` or `~/.local/share/rook/cli` |
| Desktop bundle | `$XDG_DATA_HOME/rook/app` or `~/.local/share/rook/app` |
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

Remove the CLI (binary tree and `~/.local/bin/rl`), keeping the desktop app and state:

```bash
scripts/install.sh --uninstall
```

Remove the desktop bundle, desktop entry and icon only:

```bash
./scripts/install-desktop.sh --uninstall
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
