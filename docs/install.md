# Install and first launch on Linux

The supported product is a self-contained Linux x86-64 tarball containing `rl` and its platform
`modules/` directory. Games are separate module packages and are not in the launcher archive. No
system .NET runtime is required.

Platform policy: Linux x86-64 is the supported and gated target. The daemon paths, `0600`/`0700`
modes, Unix socket, process liveness checks and installers assume a Unix host. Windows and macOS
builds, daemons and live game checks are explicitly unverified; do not treat a source build on
those platforms as supported.

The CLI and the desktop app use separate install roots under the same XDG data directory:

| Install | Root |
|---|---|
| CLI (`rl` plus its bundled `modules/`) | `${XDG_DATA_HOME:-$HOME/.local/share}/relauncher/cli` |
| Desktop bundle | `${XDG_DATA_HOME:-$HOME/.local/share}/relauncher/app` |

They share product state, never each other's files.

## Requirements

Installing an archive needs only:

- Linux x86-64 with `tar`;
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
scripts/sign-release.sh artifacts ~/keys/release-ec-private.pem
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
`RL_RELEASE_TRUST_KEY=/path/to/public.pem`; the key the launcher uses for module and registry
signatures is separate and unaffected.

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

Build or download `rl-linux-x64.tar.gz`, then run the user-level installer from this repository:

```bash
scripts/install.sh path/to/rl-linux-x64.tar.gz
```

It installs the CLI under `${XDG_DATA_HOME:-$HOME/.local/share}/relauncher/cli`, replaces the
previous tree by staging and rename, and links `~/.local/bin/rl` to `cli/rl`. A previous install
that still lives at `relauncher/app` (it contains `rl` and no `run.sh`) is migrated to `cli` by
rename first, so upgrading from an older layout needs no manual step.

Optional shell completion:

```bash
scripts/install.sh --completion bash path/to/rl-linux-x64.tar.gz
scripts/install.sh --completion zsh  path/to/rl-linux-x64.tar.gz
scripts/install.sh --completion fish path/to/rl-linux-x64.tar.gz
```

Without the installer:

```bash
mkdir -p ~/.local/opt/relauncher
tar -xzf rl-linux-x64.tar.gz -C ~/.local/opt/relauncher
ln -sfn ~/.local/opt/relauncher/rl ~/.local/bin/rl
```

Keep the bundled `modules/` beside the executable. `rl` discovers those modules relative to the
executable's real path, so a symlink is safe but a copied lone binary is not a complete install.
Game modules are installed separately into `$XDG_DATA_HOME/relauncher/user-modules`; that directory
lives outside both install roots and survives reinstall and upgrade.

```bash
rl module install path/to/minecraft-1.0.0.tar.gz
rl status
```

## Updates

The installed CLI checks the signed stable manifest at
`https://github.com/rookstudio/rook/releases/latest/download/update.json` by default:

```bash
rl update check
rl update apply
```

`update apply` downloads the archive named by the signed manifest, verifies the signed
`SHA256SUMS`, extracts into a staging tree beside the CLI root and swaps the directory atomically.
The running process keeps its old image; restart the CLI or desktop afterwards. Before the first
public release the default URL has no manifest, and that state is reported as unavailable rather
than as a successful update. Set `updates.manifest` or `RL_UPDATE_MANIFEST` to a local path or
another HTTPS source for a staging or community channel.

## Desktop app

The desktop bundle is installed separately and only owns `relauncher/app`:

```bash
./scripts/install-desktop.sh artifacts/relauncher-desktop-linux-x64
```

It verifies a tarball against signed `SHA256SUMS`/`SHA256SUMS.sig` or a sibling `.sha256` when
given an archive (`--sha256`/`--no-verify` work as for the CLI), replaces `app` by staging and
rename, and refuses while
`$XDG_DATA_HOME/relauncher/app/relauncher_desktop` is running. It writes the desktop entry and icon
under `$XDG_DATA_HOME/applications` and `$XDG_DATA_HOME/icons`. `--uninstall` removes only those
three things; the CLI tree, product data and user game modules are preserved.

The client authenticates every RPC with the daemon's per-run token. It reads the first readable
file of `RELAUNCHD_TOKEN_FILE`, `$XDG_RUNTIME_DIR/relauncher/daemon.token`,
`$XDG_STATE_HOME/relauncher/daemon.token` and `$HOME/.local/state/relauncher/daemon.token`, and
reports `DAEMON_TOKEN_MISSING` when none exists. Start the daemon before the app (`run.sh` does) or
point both at the same `RELAUNCHD_TOKEN_FILE`. The token is `0600` in a `0700` directory and is
regenerated on every daemon start.

## First launch

Start with the platform status, which names the next command for every installed game:

```bash
rl status
```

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
| CLI tree (binary and bundled modules) | `$XDG_DATA_HOME/relauncher/cli` or `~/.local/share/relauncher/cli` |
| Desktop bundle | `$XDG_DATA_HOME/relauncher/app` or `~/.local/share/relauncher/app` |
| Product database, instances, accounts | `$XDG_DATA_HOME/relauncher` or `~/.local/share/relauncher` |
| User-installed game modules | `$XDG_DATA_HOME/relauncher/user-modules` |
| Kernel workspace and content store | inside the product data directory |
| Configuration and selected game | `$XDG_CONFIG_HOME/relauncher` or `~/.config/relauncher` |
| Download and metadata cache | `$XDG_CACHE_HOME/relauncher` or `~/.cache/relauncher` |
| Daemon socket and pid | `$XDG_RUNTIME_DIR/relauncher` |
| Daemon token | `$XDG_RUNTIME_DIR/relauncher/daemon.token` (then `$XDG_STATE_HOME`/`$HOME/.local/state` when unset) |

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
rm -rf "${XDG_DATA_HOME:-$HOME/.local/share}/relauncher"
rm -rf "${XDG_CONFIG_HOME:-$HOME/.config}/relauncher"
rm -rf "${XDG_CACHE_HOME:-$HOME/.cache/relauncher}"
```

Removing the data directory also removes installed instances and the shared content store. Remove
individual instances with `rl minecraft instance delete NAME --yes` when their user data should go
first.
