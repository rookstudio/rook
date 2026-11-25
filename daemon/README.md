# relaunchd

The local gRPC daemon for ReLauncher desktop surfaces. It adapts the existing
`rl` core to the versioned protocol in `../protocol/relauncher/v1/launcher.proto`;
durable state, downloads, the kernel journal and the game process stay in the
core. The daemon does not invent an installed instance or a successful launch.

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

The core's own daemon is started on demand with `rl daemon start`. It is the
process that hosts installs and launches, so they survive the gRPC connection and
can be cancelled by operation id.

The Flutter app tries this address first and falls back to its in-process fake
backend only when nothing is listening. Force the fake with:

```bash
flutter run -d linux --dart-define=RL_BACKEND=fake
```

## Contract

Implemented RPCs:

- `Hello`
- `GetOverview`
- `GetInstance`
- `CreateOfflineAccount`
- `CreateInstance`
- `ListLoaderVersions`
- `SelectInstance`
- `DeleteInstance`
- `ListMods`
- `SearchMods`
- `AddMod`
- `RemoveMod`
- `SetModEnabled`
- `PlanInstall`
- `StartInstall`
- `StartLaunch`
- `CancelOperation`
- `WatchEvents`
- `RespondPrompt`

`GetOverview` runs `rl --json overview`; `ListLoaderVersions` runs the core's
loader catalog for one Minecraft version; `ListMods` and `SearchMods` read the
core's desired state and Modrinth discovery; `PlanInstall` runs the core's real
instance plan. Mod changes are prepared by the core CLI and attached to the
core daemon operation they submit. `StartInstall` and `StartLaunch` submit to the core daemon and
translate its progress frames into gRPC events. A cancelled or failed operation
triggers the core's idempotent `kernel recover`, so cleanup from one attempt does
not block the next.

`WatchEvents` filters the live broadcast by operation id and `after_sequence`.
It is live-only; there is no durable replay journal in this adapter yet.

## Limits

- The adapter is loopback-only and has no authentication; do not expose the port.
- Events are live-only. Reconnect/replay needs a durable per-operation journal.
- The fake backend remains for tests and for starting the UI without a core.
- The core remains the source of truth. This adapter is not a second product
  database and does not parse or rewrite credentials.
