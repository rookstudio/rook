# Portable profile

Status: current · Owner: rook · Read next: [install.md](install.md)

A portable root keeps every writable launcher file under one directory for a USB stick or
self-contained tree without touching per-user XDG/AppData locations.

## Select the root

```bash
rl --root /media/usb/rook status
RL_PORTABLE_ROOT=/media/usb/rook rl status
```

Or place an empty marker named `rook.portable` beside `rl`; the executable directory becomes the
root. Precedence: `--root` > `RL_PORTABLE_ROOT` > marker. A relative `--root` resolves against the
current directory. The flag is global (before or after the command) and reaches the daemon and
isolated command workers; `rl --root DIR daemon start|status` meet on the same socket.

## Layout

```text
<root>/
  data/rook/          product.db, kernel workspace, user modules, CLI/desktop trees
  config/rook/        user configuration
  cache/rook/         rebuildable downloads and metadata
  run/rook/           daemon socket and pid
```

`data/rook` is durable state. Deleting `cache/rook` is safe; deleting `data/rook` removes accounts, instances and the kernel journal.

## Developer profile

`--profile DIR` and `RL_PROFILE=DIR` select an isolated developer profile with the same layout.
It is not a portable installation and sets no marker. `--profile` cannot combine with `--root`;
explicit flags beat environment, and `RL_PROFILE` beats `RL_PORTABLE_ROOT`. The daemon and command
workers receive the same profile, and the daemon resolves endpoint, token and pid under it.

```bash
rl --profile /tmp/rook-dev status
RL_PROFILE=/tmp/rook-dev rl daemon start
```

## Boundaries

- Root selection happens before the store opens; a bad `--root` cannot write to the per-user profile.
- A daemon started with another root is a different profile; `rl daemon stop` does not cross roots.
- Markers are explicit; the launcher never scans parent directories.
- Game modules still use the game's own install and user-data locations.
