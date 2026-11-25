# ReLauncher desktop

Flutter desktop shell for the v1 launcher protocol. This phase uses an in-process
fake backend: it renders the same overview, plan, consent, progress, cancel and
launch flow the real daemon will serve, without touching network, disk or a game
process.

## Run

```bash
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
