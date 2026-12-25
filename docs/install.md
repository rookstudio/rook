Status: current · Owner: rook · Read next: [runbook.md](runbook.md)

# Install and first launch on Linux

> **No supported public release exists yet.** Build from source per [`../CONTRIBUTING.md`](../CONTRIBUTING.md)
> and [`../README.md`](../README.md#build-from-source). Only the source contract-5 line is supported.

A release tarball is self-contained Linux x86-64: `rl`, `libSkiaSharp.so`, `libe_sqlite3.so`,
`rl-complete`, `release-inventory.json`, bundled `modules/` (`library`, `library.local`, `sharing`,
Linux-only `proton`), `sdk-feed/`, help seed `catalog/v1/read-models/command-surface.json`, guest
assets `native/rook-sandbox`, `sandbox/worker/Re.Sandbox.Worker`,
`sandbox/module-worker/Re.Sandbox.ModuleWorker`, and one shared runtime under
`sandbox/host/fxr/<version>/libhostfxr.so` and `sandbox/shared/Microsoft.NETCore.App/<version>/`.
The sandbox host sets `DOTNET_ROOT` to `<release-root>/sandbox`; workers are framework-dependent
apphosts sharing that staged runtime. Games, `accounts` and other registry modules are separate
packages; no system .NET runtime is required. The CLI is primary; the in-tree Avalonia client
under `apps/desktop/` is separate from the CLI tarball. Linux x86-64 is the supported gated
target. Windows has native builds, CI, per-user CLI installer and loopback daemon endpoint
(unsigned until release signing); macOS has an Apple-silicon CLI build and daemon smoke but no
signed bundle or live game check.

## From a source checkout

```bash
scripts/install-local.sh
scripts/install-local.sh --completion bash
scripts/install-local.sh --archive artifacts/rl-linux-x64.tar.gz
(cd ../rook-modules && scripts/package-module.sh)
(cd ../rook-games && ./gate.sh --game drg)
scripts/install-local.sh --with-modules
rl module install ../rook-games/games/drg/artifacts/modules/drg-0.1.0-pre.tar.gz --replace
```

`install-local.sh` packages with `scripts/package-cli.sh` (output `artifacts/rl-linux-x64.tar.gz` +
`.sha256`, same as gate), verifies the sibling checksum and installs the CLI tree and `~/.local/bin/rl`.
`--with-modules` reads `artifacts/modules/*.tar.gz` from sibling `rook-games`/`rook-modules`, picks
newest per id, skips bundled ids and installs the rest (`--replace`). Completion for the current
shell refreshes by default; `--completion none` skips.

## Rook Nightly

On Linux x86-64, run `./scripts/install-nightly.py` from the launcher checkout to build and install,
or repeat it to update. With Python 3.12+ and `flock`, you can also install a trusted local build:

```bash
./scripts/install-nightly.py --archive artifacts/rook-nightly-linux-x64.tar.gz
```

Keep its adjacent `.sha256`. The checksum detects corruption, not the identity of the builder.
This local build is not a signed release. Open **Rook Nightly** in the application menu or run
`rook-nightly`. The desktop starts its own daemon on demand. `rl` and `rl-complete` in `~/.local/bin`
now use Nightly too. Standard CLI links are replaced, but the original install and data stay intact.
The first launch includes only the base modules. For an independent Nightly catalog, pass
`--catalog /path/to/feed` with a trusted build. The folder supplies that build’s signed catalog
and public trust keys. Updates keep this catalog unless you supply a new one. Do not import keys
from an untrusted download. **Manage modules → Catalog** downloads packages on demand;
**Library → Add games** also works with a local executable without a catalog.
Some modules need permission to access files or services. Choose **Not now** to leave one
inactive, then **Enable** in **Manage modules → Installed** when ready. Permission applies to
that package and profile, not to future versions.

Select an installed module to disable it without deleting files or to remove it. **Used by**
links to modules that must be disabled first, or removed first for an uninstall. Built-in
modules stay with Rook. **Other versions** lists compatible releases from the signed catalog.
**Roll back** restores a retained package, not game data. Official add-ons can only use builds
approved by the current inventory.

The private profile at `${XDG_DATA_HOME:-$HOME/.local/share}/rook-nightly/profile` is separate
from both `rook-dev` and the regular CLI. `--profile PATH` also isolates desktop preferences.
External game folders and Steam installations are **not** copies: back up saves before modding.

Close Nightly and finish active operations before switching. The installer asks the Nightly
daemon to stop without cancelling work. `./scripts/install-nightly.py --rollback` switches both
binaries back after an update, not the profile or its database schema. Use the Nightly installer
for this pair, not the stable `rl update` commands below.

## Windows package

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package-windows.ps1 -CompileInstaller
powershell -ExecutionPolicy Bypass -File scripts\check-windows-package.ps1 -InstallSmoke
```

Staged under `artifacts\rook-win-x64`, archived as `rook-win-x64.zip`; Inno Setup writes
`artifacts\Rook-Setup-<version>.exe`. Per-user (`PrivilegesRequired=lowest`, no UAC); base
`modules\` has `library`, `library.local`, `sharing` (no `proton`). Paths:
`%LOCALAPPDATA%\Programs\Rook\bin` (`rl.exe`, `rl-complete.exe`, `e_sqlite3.dll`, `libSkiaSharp.dll`,
base `modules\`), `%LOCALAPPDATA%\rook` (state, kernel workspace, cache, runtime),
`%LOCALAPPDATA%\rook\run` (loopback endpoint + pid), `%APPDATA%\rook` (small config only).
Pre-release profiles under older roots are not migrated. `rl.exe` joins per-user `PATH`; start the
daemon with `rl daemon start`; CLI upgrades use `rl update apply`, not the installer; state lives
outside the install root.

Release-only signing:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package-windows.ps1 `
  -CompileInstaller -RequireInstaller `
  -SigningCertificateThumbprint <sha1> -RequireSignature
```

Uses Windows SDK `signtool`, timestamps every PE and verifies Authenticode before publish; keep the
private key in the protected release environment, never in the repo/artifacts. Dev build:
`dotnet build src/Re.Cli.App/Re.Cli.App.csproj -c Release -r win-x64 --self-contained false`.
Windows workflow runs native tests + AOT completion frontend. Windows daemon publishes
`%LOCALAPPDATA%\rook\run\daemon.endpoint` (port + per-run token); `ROOK_RL_DAEMON_SOCKET` overrides
the record path on both platforms. Unix CLI root:
`${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli` for the standard CLI installation.

## Requirements

- Install: Linux x86-64, `tar`, `curl`, `sha256sum`, optional `openssl` (signed sums), `~/.local/bin` on `PATH`.
- Build/gate: .NET 10 SDK, Rust, Python 3, `jq`, `bc`, `strings` (binutils), `tar`; network once for SDK consumer check.
- Runtime: Java for Minecraft (managed or `JAVA_HOME`/`PATH`; `rl minecraft java doctor`); online Microsoft/Ely.by accounts need network + Secret Service (`secret-tool`); offline accounts need neither; graphical session for Minecraft/Sunrise.

## Checksums and release signatures

`./gate.sh` writes `artifacts/rl-linux-x64.tar.gz.sha256`; `scripts/install.sh <archive>` uses the
sibling checksum and fails closed on mismatch. Releases ship `SHA256SUMS` and detached ECDSA P-256
`SHA256SUMS.sig`:

```bash
scripts/release-checksums.sh artifacts
RL_RELEASE_SIGNING=1 scripts/sign-release.sh artifacts ~/keys/release-ec-private.pem
```

With both files, the installer verifies the signature against the embedded update public key then
the archive digest; bad signature or missing entry is fatal. Unsigned `SHA256SUMS` is a plain
checksum with warning; a lone `<archive>.sha256` works as before. The signed list must name the
archive. `install.sh` itself is trusted via its embedded anchor; verify through a second channel if
that matters. Anchors/overrides: `RL_UPDATE_TRUST_KEY`, rotation `RL_UPDATE_PREVIOUS_TRUST_KEY`
(release also publishes `SHA256SUMS.sig.next`; installer tries `.sig` then `.sig.next`);
`RL_REGISTRY_TRUST_KEY`, `RL_MODULE_TRUST_KEY`/`RL_MODULE_TRUST_KEYS`, `RL_REVOCATION_TRUST_KEY`.
Default official add-on feed:
`https://raw.githubusercontent.com/rookstudio/rook-registry/registry/official-addons/stable/linux-x64/inventory.v1.json`;
override `RL_OFFICIAL_ADDONS_URL` for other RIDs/channels. Explicit digest or skip:

```bash
scripts/install.sh --sha256 <64 hex chars> path/to/rl-linux-x64.tar.gz
scripts/install.sh --no-verify path/to/rl-linux-x64.tar.gz
```

`--sha256` and `--no-verify` are mutually exclusive; `--sha256` bypasses `SHA256SUMS`. With no
checksum file/flag the installer warns and continues.

## Install from a release

```bash
base=https://github.com/rookstudio/rook/releases/latest/download
curl -fLO "$base/rl-linux-x64.tar.gz"; curl -fLO "$base/SHA256SUMS"; curl -fLO "$base/SHA256SUMS.sig"
sha256sum --ignore-missing -c SHA256SUMS
tag=<release-tag>
curl -fLO "https://raw.githubusercontent.com/rookstudio/rook/$tag/scripts/install.sh"
chmod +x install.sh; ./install.sh rl-linux-x64.tar.gz
```

Installs under `${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli` by staging+rename and links
`~/.local/bin/rl` to `cli/rl`. Use `rl update apply` for upgrades. Completion:
`./install.sh --completion bash|zsh|fish|powershell <archive>`. Bash/zsh/fish/PowerShell use the AOT
`rl-complete` frontend; first live Tab writes a snapshot, later Tabs answer in ms. Generated scripts
carry no absolute cache path, so `XDG_CACHE_HOME`, `RL_PORTABLE_ROOT` and a portable marker carry
the cache. Fish/PowerShell stay preview until CI exercises them. `rl cache status|refresh` (with
`--force`) manages `${XDG_CACHE_HOME:-$HOME/.cache}/rook/completion.json` (or portable cache);
rebuildable/safe to delete; module/trust/profile changes invalidate it.

Manual extraction (does not verify `SHA256SUMS.sig`):

```bash
sha256sum --ignore-missing -c SHA256SUMS
cli_root="${XDG_DATA_HOME:-$HOME/.local/share}/rook/cli"
mkdir -p "$cli_root" "$HOME/.local/bin"; tar -xzf rl-linux-x64.tar.gz -C "$cli_root"
ln -sfn "$cli_root/rl" "$HOME/.local/bin/rl"; ln -sfn "$cli_root/rl-complete" "$HOME/.local/bin/rl-complete"
export PATH="$HOME/.local/bin:$PATH"
```

Keep native libraries, `modules/`, `sdk-feed/`, `catalog/`, `native/rook-sandbox` and the whole
`sandbox/` tree (worker apphosts plus the shared `host/` and `shared/` runtime) beside the
executable; modules resolve relative to the executable's real path. Game modules install
to `$XDG_DATA_HOME/rook/user-modules`, outside install roots, surviving reinstall/upgrade:
`rl module install path/to/minecraft-0.1.0-pre.tar.gz`, then `rl status`.

## Updates

The installed CLI checks the signed stable manifest at
`https://github.com/rookstudio/rook/releases/latest/download/update.json`: `rl update check`,
`rl update apply` (or `--repair` for same-version reinstall), `rl update rollback`. `apply` verifies
manifest digest, signed `SHA256SUMS` and signature, extracts to staging beside the CLI root, runs
`staging/rl --version` and swaps atomically; replaced tree becomes `cli.previous`; `rollback` keeps
it as `cli.failed-<id>`. A signed manifest not newer than running is refused unless `--repair`.
Restart the CLI after update. A future desktop bundle uses `rl update desktop check|apply|rollback`
targeting `rook/app`, never touching `rook/cli` or user modules. An idle daemon is stopped/restarted
from the new tree; a busy daemon (or one hosting the update) defers restart. `rl daemon status`
reports version/wire protocol and `Skew` on mismatch; direct commands refuse another protocol
generation. Missing manifest = "not configured"; invalid signature/digest/archive/staged binary fails
closed before swap. `updates.manifest` or `RL_UPDATE_MANIFEST` selects a local/other HTTPS source.

## Desktop client

`apps/desktop/Rook.Desktop.App` over `apps/desktop/Rook.Desktop.Core`; run from source after
`rl daemon start`: `dotnet run --project apps/desktop/Rook.Desktop.App -c Release` (accepts
`--profile PATH`/`--root PATH`). For [local Nightly](#rook-nightly) use the menu instead. Signed desktop bundles and `rl update desktop` distribution are
future work. The typed daemon protocol/`Re.Daemon.Client` is the transport; clients authenticate
with the per-run token. Unix endpoint `$XDG_RUNTIME_DIR/rook/daemon.sock` + `daemon.token` (or
`$XDG_DATA_HOME/rook/run`), `ROOK_RL_DAEMON_SOCKET` overrides; token is `0600` in a `0700` dir,
regenerated each start.

## First launch

```bash
rl module registry list
rl module registry install minecraft
rl status
rl account login-capability minecraft:client-download
rl minecraft play                # or: rl minecraft play --demo
```

`rl status` shows a reason/next action per game; `rl module list --details` shows manifests/paths.
Install a [compatible account provider](accounts.md) or use the official demo. The guided run
never creates an offline account and asks for missing version/loader, shows hosts/size and asks
before launch. `--yes` takes recommended release/vanilla and consents to sources + launch; split
with `--allow-sources all` and `--allow-launch`. Explicit path: `rl account login-capability
minecraft:client-download`, `rl account use NAME --for minecraft`, `rl minecraft instance create Main
--game-version 1.21.1`, `rl minecraft instance install main --allow-sources all`,
`rl minecraft instance launch main --allow-launch`.

## Where state lives

| What | Default |
|---|---|
| CLI tree / future desktop bundle | `$XDG_DATA_HOME/rook/cli` / `$XDG_DATA_HOME/rook/app` |
| Product DB, instances, accounts / user modules | `$XDG_DATA_HOME/rook` / `$XDG_DATA_HOME/rook/user-modules` |
| Kernel workspace/content store | inside product data directory |
| Config / selected game; cache | `$XDG_CONFIG_HOME/rook`; `$XDG_CACHE_HOME/rook` |
| Daemon socket/pid; token | `$XDG_RUNTIME_DIR/rook`; `daemon.token` (then `$XDG_STATE_HOME`/`$HOME/.local/state` when unset) |

`RL_KERNEL_STORE_ROOTS` adds content-store roots after primary as an OS path list (`:`, `;`);
lookup/materialization use first root holding a blob, admission prefers root below target else most
free space. `rl storage usage|verify` audits roots/addressed bytes. Guest `kernel-store` modules
resolve extra roots under the grant (in approval fingerprint/scopes). `RL_KERNEL_STORE_CAPACITY`
sets soft byte targets (`ROOT=SIZE`, e.g. `1KiB`, `10GiB`, bytes): placement preference, not quota;
admission fills below-target roots then falls back to free space. `rl storage rebalance` plans
overflow moves; `--yes` performs verified moves; no background process; roots without target are
never drained. Variables are read at startup. Online credentials live in Secret Service behind
opaque references, never the database; unavailable/locked vault is a named failure, not plaintext.

## Remove

`scripts/install.sh --uninstall` removes the CLI tree and `~/.local/bin/rl`, keeping a separate
desktop bundle and product state. To delete state too: `rm -rf` for
`${XDG_DATA_HOME:-$HOME/.local/share}/rook`, `${XDG_CONFIG_HOME:-$HOME/.config}/rook` and
`${XDG_CACHE_HOME:-$HOME/.cache}/rook`. Deleting state removes instances and the shared content
store; remove instances first with `rl minecraft instance delete NAME --yes` if user data should go first.
