# relaunchd

The local gRPC daemon for ReLauncher desktop surfaces (protocol v4). It adapts the
existing `rl` core to the versioned protocol in `../protocol/relauncher/v1/launcher.proto`;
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
- `ListOperations`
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

`WatchEvents` subscribes first, replays the retained events of one operation
with `sequence > after_sequence`, then streams the live remainder without
repeating the terminal `Command`/`Finished` pair. An empty `operation_id` keeps
the all-operations live stream; an unknown non-empty id answers gRPC `NOT_FOUND`
instead of hanging. The last 32 finished operations stay replayable, each with a
bounded history (the newest 2048 events). Running operations are never pruned.

`ListOperations` is the discovery half of that flow: it returns every retained
operation, newest started first, so a surface that reconnects can attach to work
it did not start in this process. Each `OperationSummary` carries the status
(`running` until the terminal `Finished` event sets `succeeded`, `failed` or
`cancelled`), `started_at_ms`, `finished_at_ms` (zero while running) and
`last_sequence` (the highest sequence emitted). A surface calls `ListOperations`,
picks an operation id and calls `WatchEvents { operation_id, after_sequence }`
with its own checkpoint — or `0` for the whole retained history. Status and the
finish timestamp are written in the same path that emits `Finished`, so a summary
never reports a terminal state the stream did not produce.

## Limits

- The adapter is loopback-only and has no authentication; do not expose the port.
- Event history is in-memory and process-local: it survives a client reconnect,
  not a daemon restart. A durable journal is still out of scope.
- `StartCommand` is foreground: it owns the child until exit or cancellation.
  The CLI's own background daemon remains available through its commands, but
  this adapter does not attach a submitted background operation yet.
- `ListOperations` only lists operations this daemon process started and still
  retains; it is not a view of the CLI's background daemon and does not survive a
  restart.
- Prompt answers are not bridged. `ShowAsync` instructions stream as logs; a
  command that needs a selection or confirmation must receive its flags from the
  generated form.
- The fake backend remains for tests and for starting the UI without a core.
- The core remains the source of truth. This adapter is not a second product
  database and does not parse or rewrite credentials.
