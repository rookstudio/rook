# ReLauncher desktop

Flutter desktop shell for the v1 launcher protocol. This phase uses an in-process
fake backend: it renders the same overview, plan, consent, progress, cancel and
launch flow the real daemon will serve, without touching network, disk or a game
process.

The visual language follows ReClash: a near-black surface ladder, mint accent,
large soft cards and a sidebar-first desktop layout. The UI is built on
[`prism_ui`](https://github.com/Hoxiee/prism_ui), included as a git submodule at
`plugins/prism_ui` on the `dev` branch.

## Run

```bash
git submodule update --init --recursive
flutter pub get
flutter run -d linux
```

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

The screen talks to `LauncherGateway`; `FakeLauncherGateway` is the current
implementation. The future gRPC client implements the same interface, so the
widgets do not change when the backend is swapped.

## Layout

- `lib/src/ui/launcher_shell.dart` — sidebar/dock shell, top bar, install and launch consent entry points.
- `lib/src/ui/home_page.dart` — featured game, profile and library summary.
- `lib/src/ui/library_page.dart` — ecosystem/instance management.
- `lib/src/ui/activity_page.dart` — live operation progress and retained logs.
- `lib/src/ui/settings_page.dart` — profile, protocol and backend facts.
- `lib/src/ui/components.dart` — shared cards, marks and operation widgets.

## License note

`prism_ui` is GPL-3.0 while this repository is MIT. A distributed binary that
includes both is a combined work under GPL-3.0 until the dependency is
relicensed or replaced.
