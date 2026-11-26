import 'package:fixnum/fixnum.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';

void main() {
  test('overview survives the v1 wire round trip', () {
    final overview = Overview(
      schemaVersion: 1,
      selectedAccountId: 'offline:steve',
      accounts: [
        Account(
          id: 'offline:steve',
          provider: 'offline',
          username: 'Steve',
          offline: true,
          selected: true,
        ),
      ],
      games: [
        Game(
          id: 'eco:minecraft',
          name: 'Minecraft',
          ready: true,
          summary: 'Ready',
          selectedInstanceId: 'main',
          instances: [
            Instance(
              id: 'main',
              name: 'Main',
              gameId: 'eco:minecraft',
              gameVersion: '1.21.1',
              installed: true,
              selected: true,
            ),
          ],
        ),
      ],
    );

    final decoded = Overview.fromBuffer(overview.writeToBuffer());

    expect(decoded.schemaVersion, 1);
    expect(decoded.accounts.single.offline, isTrue);
    expect(decoded.games.single.instances.single.id, 'main');
    expect(decoded.games.single.selectedInstanceId, 'main');
  });

  test('handshake states the protocol and data schema', () {
    final hello = HelloResponse(
      protocolVersion: 3,
      daemonVersion: 'fake-0.1.0',
      schemaVersion: 1,
    );

    final decoded = HelloResponse.fromBuffer(hello.writeToBuffer());

    expect(decoded.protocolVersion, 3);
    expect(decoded.schemaVersion, 1);
    expect(decoded.daemonVersion, 'fake-0.1.0');
  });

  test('event oneof preserves progress and terminal state', () {
    final progress = Event(
      operationId: 'install:main',
      sequence: Int64(7),
      progress: Progress(
        stageKey: 'download',
        stage: 'Downloading',
        fraction: 0.42,
        completedBytes: Int64(120),
        totalBytes: Int64(300),
      ),
    );
    final finished = Event(
      operationId: 'install:main',
      sequence: Int64(8),
      finished: OperationFinished(status: 'succeeded'),
    );

    final decodedProgress = Event.fromBuffer(progress.writeToBuffer());
    final decodedFinished = Event.fromBuffer(finished.writeToBuffer());

    expect(decodedProgress.whichKind(), Event_Kind.progress);
    expect(decodedProgress.progress.fraction, closeTo(0.42, 0.0001));
    expect(decodedProgress.progress.completedBytes.toInt(), 120);
    expect(decodedFinished.whichKind(), Event_Kind.finished);
    expect(decodedFinished.finished.status, 'succeeded');
  });

  test('command result and its event survive the v1 wire round trip', () {
    final result = CommandResult(
      succeeded: true,
      fields: [CommandField(label: 'Instance', value: 'main')],
      payloadJson: '{"id":"main"}',
      dataJson: '{"succeeded":true}',
      exitCode: 0,
    );
    final event = Event(
      operationId: 'command-1',
      sequence: Int64(3),
      command: result,
    );

    final decoded = Event.fromBuffer(event.writeToBuffer());

    expect(decoded.hasCommand(), isTrue);
    expect(decoded.command.succeeded, isTrue);
    expect(decoded.command.fields.single.value, 'main');
    expect(decoded.command.payloadJson, '{"id":"main"}');
    expect(decoded.command.dataJson, '{"succeeded":true}');
    expect(decoded.sequence, Int64(3));
  });

  test('instance carries the java policy and launch settings', () {
    final instance = Instance(
      id: 'main',
      java: JavaPolicy(mode: 'Managed', requiredMajor: 21),
      launch: LaunchSettings(
        minimumMemoryMib: 512,
        maximumMemoryMib: 4096,
        window: WindowSettings(width: 1280, height: 720),
        server: ServerSettings(address: 'example.invalid', port: 25565),
        extraJvmArguments: ['-XX:+UseG1GC'],
        environmentVariables: [const MapEntry('A', 'B')],
      ),
    );

    final decoded = Instance.fromBuffer(instance.writeToBuffer());

    expect(decoded.java.mode, 'Managed');
    expect(decoded.java.requiredMajor, 21);
    expect(decoded.launch.maximumMemoryMib, 4096);
    expect(decoded.launch.window.width, 1280);
    expect(decoded.launch.server.port, 25565);
    expect(decoded.launch.environmentVariables['A'], 'B');
  });
}
