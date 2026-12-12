# rookd

The local gRPC edge for Rook desktop surfaces (protocol v1). It adapts the
versioned protocol in `../protocol/rook/v1/launcher.proto` to the CLI's own
daemon (`rl daemon run`). On Unix the edge connects over a Unix domain socket; on Windows the
core publishes a private loopback TCP endpoint record because the Rust edge and the .NET daemon
share no native Unix-socket client. Command execution, the
operation ledger, replay and cancellation all live in that one daemon; this
process keeps no operation store and no command child. Durable state, downloads,
the kernel journal and the game process stay in the core. The edge does not
invent an installed instance or a successful launch.

It carries no game logic. The surface reads `rl overview` through `RunCommand` for accounts and
every installed module's readiness/instances, then executes whatever product commands the modules
declare through `RunCommand` and `StartCommand`. Test fixtures and the desktop fake backend do name
sample games; production daemon code branches only on module declarations.

## Run

From the repository root:

```bash
cargo run --manifest-path daemon/Cargo.toml
```

It listens on `127.0.0.1:47654` by default. Override with `--port PORT` (including `0` for an
ephemeral port), `--listen HOST:PORT`, or `ROOKD_LISTEN`:

```bash
cargo run --manifest-path daemon/Cargo.toml -- --port 0
cargo run --manifest-path daemon/Cargo.toml -- --listen 127.0.0.1:50051
```

`--port` and `--listen` are mutually exclusive. The bound port is printed on the
`rookd listening on` line.

Windows x64 builds inherit `.cargo/config.toml` and statically link the MSVC CRT, so a clean host
does not need `VCRUNTIME140.dll` or the UCRT redistributable.

The edge finds the core executable in this order:

1. `ROOK_RL=/absolute/path/to/rl`;
2. `rl` beside the running `rookd` (the packaged bundle layout);
3. a development build at `artifacts/rl-publish/rl` (also under `rook/`);
4. `rl` on `PATH`.

It then talks to the core daemon on the first of:

1. `RL_PROFILE` (profile runtime root, when set);
2. `ROOK_RL_DAEMON_SOCKET`;
3. `$XDG_RUNTIME_DIR/rook/daemon.sock`;
4. `$XDG_DATA_HOME/rook/run/daemon.sock` (`$HOME/.local/share` when unset).

On Windows the same override names the endpoint record, and the default is
`%APPDATA%\rook\run\daemon.endpoint`. A developer profile (`RL_PROFILE`) puts the record at
`$RL_PROFILE/run/rook/daemon.endpoint`. The record contains a loopback port and a per-run bearer
token; every core connection must present that token before its request. The same resolution is used
by `rl` itself (`ProductPaths.DaemonSocket`). When the endpoint is absent, the edge runs
`rl daemon run` once and waits up to ten seconds for it to bind. A daemon that is already listening
is never disturbed.

The Flutter app tries this address first and falls back to its in-process fake
backend only when nothing is listening. Force the fake with:

```bash
flutter run -d linux --dart-define=RL_BACKEND=fake
```

## Authentication

Every RPC must carry the per-run token in gRPC metadata `x-rook-token`.
A missing or wrong token is rejected with `UNAUTHENTICATED`; the comparison is
constant-time. The daemon does not use TLS, so the token is the only credential.

On every start the daemon writes 32 random bytes as 64 lowercase hex characters to the first of:

1. `--token-file PATH`;
2. `RL_PROFILE` (`$RL_PROFILE/run/rook/daemon.token`);
3. `ROOKD_TOKEN_FILE`;
4. `$XDG_RUNTIME_DIR/rook/daemon.token` (when `XDG_RUNTIME_DIR` is set);
5. `$XDG_STATE_HOME/rook/daemon.token`;
6. `$HOME/.local/state/rook/daemon.token`;
7. Windows: `%LOCALAPPDATA%\rook\daemon.token` (or the `USERPROFILE` equivalent).

Startup prints `token: <path>`; the token value itself is never printed or
logged. It is regenerated on every start, so a restarted daemon invalidates
connections that still hold the previous token.

Next to the token the daemon writes `rookd.pid` (`0600`) containing its
decimal process id and a newline. The file is removed on a graceful shutdown
and lets a script prove the listener on the port belongs to this daemon.

## Contract

Implemented RPCs:

- `Hello`
- `RunCommand`
- `StartCommand`
- `AnswerPrompt`
- `ListOperations`
- `CancelOperation`
- `WatchEvents`

`RunCommand` asks the core daemon to run `rl --json --no-color <argv>` and returns
the parsed fields, typed payload JSON and the whole `data` object. A command-level
refusal is a normal `CommandResult` with `succeeded=false`; a transport failure, a
missing or wrong token, a missing backend, or a saturated cap is a gRPC error.

`StartCommand` starts a core-daemon command session with piped stdin and stderr.
Each stderr line is a log event; JSON progress frames emitted by the core
(`RL_PROGRESS_STREAM=1`) become `Progress` events. An `IPrompt` request
(`RL_PROMPT_STREAM=1`) becomes a `Prompt` event instead of a log line.
`AnswerPrompt` is forwarded to the session, which checks the pending prompt id,
writes the answer to the child's stdin, and rejects stale or finished prompts.
The parsed terminal result is a `Command` event followed by `Finished`.
Cancellation stops the child process tree and reports `cancelled`. This is how
the generated GUI forms reach sign-in, installs, repairs, pack imports, Java
installs and game setup without a game-specific RPC. `RunCommand` remains
non-interactive and has no prompt channel.

`WatchEvents` forwards to the core daemon's subscription: it replays that
operation's retained frames with `sequence > after_sequence`, then streams the
live remainder without repeating the terminal pair. An empty `operation_id` keeps
the all-operations live stream; an unknown non-empty id answers gRPC `NOT_FOUND`
instead of hanging. The core keeps the last 32 finished command operations
replayable, each with bounded history (the newest 2048 frames); running
operations are never pruned.

`ListOperations` is the discovery half of that flow: it returns the core daemon's
merged ledger — kernel operations and command sessions — newest started first, so
a surface that reconnects can attach to work it did not start in this process.
Each `OperationSummary` carries the status, `started_at_ms`, `finished_at_ms`
(zero while running) and `last_sequence` (the highest sequence emitted). A
surface calls `ListOperations`, picks an operation id and calls
`WatchEvents { operation_id, after_sequence }` with its own checkpoint — or `0`
for the whole retained history. Status and the finish timestamp are written in
the same path that emits `Finished`, so a summary never reports a terminal state
the stream did not produce.

## One operation ledger

The core daemon is the only ledger. It spawns every command, parses the machine
stream, retains the sequence-numbered history and answers replay, list, cancel
and prompt-answer requests. Kernel operations already hosted there (installs,
repairs, probes) publish into the same event ledger, which is why one
`ListOperations` shows both. The edge keeps only its token, the gRPC limits and a
forwarding connection per RPC; nothing it holds can disagree with the daemon.

Command sessions are in memory in the core daemon and bounded like the desktop
always expected: the newest 32 finished sessions stay listable and replayable,
each with the newest 2048 frames. A crashed daemon loses its in-memory command
sessions; the kernel journal remains the durable record for kernel work.

## Limits

- The adapter is loopback-only. Every RPC requires the per-run token described
  above; there is still no TLS, so the token file and local transport are the
  trust boundary.
- `StartCommand` enforces a 30-minute wall clock. A child that runs longer is
  cancelled and reported with a terminal `failed` event.
- At most 8 live command sessions run at once. A further `StartCommand` is
  rejected with `RESOURCE_EXHAUSTED` until a slot is released.
- Captured stdout is capped at 4 MiB and captured stderr at 1 MiB, keeping the
  newest bytes/lines. Event history is bounded per operation.
- `SIGINT` or `SIGTERM` stops accepting and drains in-flight RPCs for up to two
  seconds, then exits 0 and removes its pid file. Command children belong to the
  core daemon and keep running; a surface reattaches after a restart and watches
  them from its last sequence.
- The merged list is exactly the core daemon's ledger. Kernel operations keep
  their existing lifecycle and durable journal; command sessions are in memory
  and retained only as long as that daemon lives.
- `StartCommand` is foreground from the surface's point of view: it owns the
  session until exit or cancellation. A second `StartCommand` for work the core
  daemon already hosts is still a new session; use the merged list and
  `WatchEvents` to follow kernel work.
- Prompt answers are bridged only for `StartCommand` sessions. `RunCommand` stays
  bounded and non-interactive; a command that needs a selection or confirmation
  must run through `StartCommand`.
- The fake backend remains for tests and for starting the UI without a core.
- The core remains the source of truth. This edge is not a second product
  database and does not parse or rewrite credentials.
