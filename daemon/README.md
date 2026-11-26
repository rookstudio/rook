# relaunchd

The local gRPC daemon for ReLauncher desktop surfaces. It adapts the existing
`rl` core to the versioned protocol in `../protocol/relauncher/v1/launcher.proto`;
durable state, downloads, the kernel journal and the game process stay in the
core. The daemon does not invent an installed instance or a successful launch.

It knows no game. The surface reads `GetOverview` for accounts and every installed
module's readiness/instances, then executes whatever product commands the modules
declare through `RunCommand` and `StartCommand`.

## Run

From the repository root:

```bash
cargo run --manifest-path daemon/Cargo.toml
```

It listens on `127.0.0.1:47654` by default. Override with `--listen` or
`RELAUNCHD_LISTEN`:

```bash
cargo run --manifest-path daemon/Cargo.toml -- --listen 127.0.0.1:50051
```

The adapter finds the core in this order:

1. `RELAUNCH_RL=/absolute/path/to/rl`;
2. a development build at `artifacts/rl-publish/rl` (also under `launcher/`);
3. `rl` on `PATH`.

The Flutter app tries this address first and falls back to its in-process fake
backend only when nothing is listening. Force the fake with:

```bash
flutter run -d linux --dart-define=RL_BACKEND=fake
```

## Contract

Implemented RPCs:

- `Hello`
- `GetOverview`
- `RunCommand`
- `StartCommand`
- `CancelOperation`
- `WatchEvents`

`RunCommand` runs `rl --json --no-color <argv>` and returns the parsed fields,
typed payload JSON and the whole `data` object. A command-level refusal is a
normal `CommandResult` with `succeeded=false`; only a transport failure is a gRPC
error.

`StartCommand` runs the same command with piped stderr. Each stderr line is a log
event; JSON progress frames emitted by the core (`RL_PROGRESS_STREAM=1`) become
`Progress` events; the parsed terminal result is a `Command` event followed by
`Finished`. Cancellation kills the child process tree and reports `cancelled`.
This is how the generated GUI forms reach sign-in, installs, repairs, pack
imports, Java installs and game setup without a game-specific RPC.

`WatchEvents` filters the live broadcast by operation id and `after_sequence`.
It is live-only; there is no durable replay journal in this adapter yet.

## Limits

- The adapter is loopback-only and has no authentication; do not expose the port.
- Events are live-only. Reconnect/replay needs a durable per-operation journal.
- `StartCommand` is foreground: it owns the child until exit or cancellation.
  The CLI's own background daemon remains available through its commands, but
  this adapter does not attach a submitted background operation yet.
- Prompt answers are not bridged. `ShowAsync` instructions stream as logs; a
  command that needs a selection or confirmation must receive its flags from the
  generated form.
- The fake backend remains for tests and for starting the UI without a core.
- The core remains the source of truth. This adapter is not a second product
  database and does not parse or rewrite credentials.
