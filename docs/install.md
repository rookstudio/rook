# Install and first launch on Linux

The supported product is a self-contained Linux x86-64 tarball containing `rl` and its platform
`modules/` directory. Games are separate module packages and are not in the launcher archive. No
system .NET runtime is required.

## Requirements

- Linux x86-64 with a working `tar`.
- A Java runtime for Minecraft. `rl` can install a managed runtime, or use one found through
  `JAVA_HOME`/`PATH`; `rl minecraft java doctor` reports what it sees.
- Online Microsoft or Ely.by accounts need network access and a working Secret Service
  (`secret-tool`). Offline accounts need neither.
- A graphical session for Minecraft itself. Sunrise is also a graphical client.

## Install

Build or download `rl-linux-x64.tar.gz`, then run the user-level installer from this repository:

```bash
scripts/install.sh path/to/rl-linux-x64.tar.gz
```

It installs the launcher under
`${XDG_DATA_HOME:-$HOME/.local/share}/relauncher/app`, replaces the previous tree by rename, and
links `~/.local/bin/rl`. `~/.local/bin` must be on `PATH`.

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
is deliberately outside the launcher tree and survives reinstall and upgrade.

```bash
rl module install path/to/minecraft-1.0.0.tar.gz
rl status
```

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
questions without a prompt; `--yes` takes the recommended release and vanilla. Non-interactive scripts use explicit
consent:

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
| Product database, instances, accounts | `$XDG_DATA_HOME/relauncher` or `~/.local/share/relauncher` |
| Kernel workspace and content store | inside the product data directory |
| Configuration and selected game | `$XDG_CONFIG_HOME/relauncher` or `~/.config/relauncher` |
| Download and metadata cache | `$XDG_CACHE_HOME/relauncher` or `~/.cache/relauncher` |
| Daemon socket and pid | `$XDG_RUNTIME_DIR/relauncher` |

Online credentials are never stored in the database; they live in Secret Service behind opaque
references. An unavailable or locked vault is a named failure, not a plaintext fallback.

## Remove

```bash
rm -f ~/.local/bin/rl
rm -rf "${XDG_DATA_HOME:-$HOME/.local/share}/relauncher"
rm -rf "${XDG_CONFIG_HOME:-$HOME/.config}/relauncher"
rm -rf "${XDG_CACHE_HOME:-$HOME/.cache/relauncher}"
```

Removing the data directory also removes installed instances and the shared content store. Remove
individual instances with `rl minecraft instance delete NAME --yes` when their user data should go
first.
