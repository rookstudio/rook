# ReLauncher desktop

Flutter desktop shell for the v1 launcher protocol. It talks to the local gRPC
daemon, which adapts the real `rl` core: overview, offline account creation,
instance creation, install plans, downloads, cancellation and supervised launch
all come from the same durable state as the CLI. An in-process fake remains for
tests and for opening the UI without a daemon.

The visual language follows ReClash: a near-black surface ladder, mint accent,
large soft cards and a sidebar-first desktop layout. The UI is built on
[`prism_ui`](https://github.com/Hoxiee/prism_ui), included as a git submodule at
`plugins/prism_ui` on the `dev` branch.

## Run

From the repository root, one command builds/starts both pieces and opens the
release window:

```bash
scripts/desktop.sh
```

For development:

```bash
git submodule update --init --recursive
flutter pub get
flutter run -d linux
```

The app tries loopback gRPC at `127.0.0.1:47654` first. Start the daemon from
the repository root with:

```bash
cargo run --manifest-path ../../daemon/Cargo.toml
```

If nothing is listening, it falls back to `FakeLauncherGateway`. Force the fake
with `--dart-define=RL_BACKEND=fake`; otherwise the app tries gRPC first. The top
bar and Settings report which backend is actually driving the screen.

On a fresh profile the Home screen asks for an offline player name, then for an
instance name, Minecraft version and optional mod loader. Choosing Fabric, Quilt,
Forge, NeoForge or LiteLoader fetches the core's compatible loader catalog and
uses the recommended build when the version field is left blank. Creating the
instance records desired state only; the normal install review still shows every
host and byte count before any download starts.

## Verify

```bash
flutter analyze
flutter test
flutter build linux --release
```

## Protocol

The source of truth is `../../protocol/relauncher/v1/launcher.proto`. Generated
Dart messages live under `lib/src/protocol`. Regenerate with:

```bash
dart pub global activate protoc_plugin
./tool/generate_protocol.sh
```

The screen talks to `LauncherGateway`. `GrpcLauncherGateway` is the real
transport; `FakeLauncherGateway` remains the deterministic test double and the
fallback when no daemon is listening. The gRPC stubs are generated with
`--dart_out=grpc:` by `tool/generate_protocol.sh`.

## First-run path

1. Start `relaunchd` (above).
2. Run the app; the badge reads `GRPC DAEMON`.
3. Create an offline player and an instance on Home.
4. Open Library, review the install plan, approve the exact hosts, install.
5. Return Home and press Play; the operation dock and Activity show live progress
   until the game exits or is cancelled.
6. Use the gear on any instance to set it as the default, manage its mods or
   delete it. Deletion needs a second confirming tap and removes the instance's
   files. The mods sheet searches Modrinth through the core and records every
   add/remove/enable/disable as a watched daemon operation.

## Layout

- `lib/src/ui/launcher_shell.dart` — sidebar/dock shell, top bar, install and launch consent entry points.
- `lib/src/ui/home_page.dart` — featured game, profile and library summary.
- `lib/src/ui/library_page.dart` — ecosystem/instance management.
- `lib/src/ui/activity_page.dart` — live operation progress and retained logs.
- `lib/src/ui/settings_page.dart` — profile, protocol and backend facts.
- `lib/src/ui/overlays.dart` — install/launch review, instance management and mod sheets.
- `lib/src/ui/components.dart` — shared cards, marks and operation widgets.

## License note

`prism_ui` is GPL-3.0 while this repository is MIT. A distributed binary that
includes both is a combined work under GPL-3.0 until the dependency is
relicensed or replaced.
