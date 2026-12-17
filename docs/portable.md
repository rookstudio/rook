# Portable profile

Status: current · Owner: rook · Read next: [install.md](install.md)

A portable root keeps every writable launcher file under one directory, so a USB stick or a
self-contained test tree can move between machines without touching the per-user XDG/AppData
locations.

## Select the root

Three forms select the same profile:

```bash
rl --root /media/usb/rook status
RL_PORTABLE_ROOT=/media/usb/rook rl status
```

Or place an empty marker named `rook.portable` beside the `rl` executable; the executable's
directory becomes the portable root. The `--root` flag wins over `RL_PORTABLE_ROOT`, which wins
over the marker. A relative `--root` is resolved against the current directory; the environment
variable and marker are absolute by construction.

The flag is global: it may appear before or after the command, and the daemon and isolated command
workers receive the same root. `rl --root DIR daemon start` and a later `rl --root DIR daemon status`
therefore meet on the same socket.

## Layout

```text
<root>/
  data/rook/          product.db, kernel workspace, user modules, CLI/desktop trees
  config/rook/        user configuration
  cache/rook/         rebuildable downloads and metadata
  run/rook/           daemon socket and pid
```

`data/rook` is the durable state. Deleting `cache/rook` is safe; deleting `data/rook` removes the
profile's accounts, instances and kernel journal.

## Developer profile

`--profile DIR` and `RL_PROFILE=DIR` select an isolated developer profile with the same on-disk
layout. A profile is not a portable installation: it does not set the portable marker.
`--profile` cannot be combined with `--root`; an explicit flag wins over the environment, and when
both environment variables are set `RL_PROFILE` wins over `RL_PORTABLE_ROOT`.

```bash
rl --profile /tmp/rook-dev status
RL_PROFILE=/tmp/rook-dev rl daemon start
```

The daemon and isolated command workers receive the same `--profile`, and the daemon resolves its
endpoint, token and pid under that profile. Use a fresh profile for tests; it never touches the
per-user store or modules.

## Boundaries

- The portable root is selected before the store is opened, so a bad `--root` cannot write to the
  per-user profile.
- The daemon is launched with the same root. A daemon started without it is a different profile;
  `rl daemon stop` from one root does not stop the other.
- A marker is intentionally explicit. The launcher never scans parent directories for one, because
  that would silently capture an unrelated project tree.
- Game modules still read the game's own install and user-data locations. The portable root changes
  launcher state, not where a game itself stores saves.
