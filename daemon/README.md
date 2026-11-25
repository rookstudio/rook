# relaunchd

The local gRPC daemon for ReLauncher surfaces. This is the first transport slice,
not the final product host: the overview and operations are in-memory, and no
game process is started.

## Run

```bash
cargo run --manifest-path daemon/Cargo.toml
```

It listens on `127.0.0.1:47654` by default. Override with `--listen` or
`RELAUNCHD_LISTEN`:

```bash
cargo run --manifest-path daemon/Cargo.toml -- --listen 127.0.0.1:50051
```

The Flutter app tries this address first and falls back to its in-process fake
backend when nothing is listening. Force the fake with:

```bash
flutter run -d linux --dart-define=RL_BACKEND=fake
```

## Contract

The source of truth is `../protocol/relauncher/v1/launcher.proto`. Implemented
RPCs:

- `Hello`
- `GetOverview`
- `GetInstance`
- `PlanInstall`
- `StartInstall`
- `StartLaunch`
- `CancelOperation`
- `WatchEvents`
- `RespondPrompt`

`StartInstall` and `StartLaunch` validate consent, then emit progress/log events
over `WatchEvents`. `WatchEvents` filters the live broadcast by operation id and
`after_sequence`; it does not retain a replay history yet.

## Limits

- Overview, install and launch state live in memory and reset with the process.
- Install/launch are simulations; no network, disk, JVM or game process is touched.
- Events are live-only; reconnect/replay needs a durable per-operation journal.
- The daemon is loopback-only and has no authentication; do not expose the port.
- This is not the final core. The `.NET` product host remains the source of truth
  until the Rust daemon owns real operations.
