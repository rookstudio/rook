import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:relauncher_desktop/src/backend/grpc_launcher_gateway.dart';
import 'package:relauncher_desktop/src/domain/payloads.g.dart';
import 'package:relauncher_desktop/src/state/command_data.dart';

/// The real transport contract: a headless daemon and the gRPC edge are
/// started by scripts/check-desktop-daemon.sh, then this suite speaks the same
/// protocol the window does. It is skipped in a plain `flutter test` run.
const _enabled = bool.fromEnvironment('RL_DAEMON_INTEGRATION');
const _port = int.fromEnvironment('RL_TEST_PORT', defaultValue: 47654);

void main() {
  if (!_enabled || Platform.environment['RL_DAEMON_INTEGRATION'] != '1') {
    return;
  }

  late GrpcLauncherGateway gateway;
  setUpAll(() {
    gateway = GrpcLauncherGateway(port: _port);
  });
  tearDownAll(() => gateway.dispose());

  test('hello negotiates the protocol', () async {
    final hello = await gateway.hello();
    expect(hello.protocolVersion, 1);
    expect(hello.schemaVersion, 1);
    expect(hello.daemonVersion, startsWith('relaunchd-'));
  });

  test('overview is a typed payload', () async {
    final result = await gateway.runCommand(const ['overview']);
    expect(result.succeeded, isTrue);
    expect(result.payloadType, 'LauncherOverview');
    expect(result.schemaVersion, 1);
    expect(typedCommandPayload(result), isA<LauncherOverview>());
  });

  test('settings read, write and the typed contract round-trip', () async {
    final listed = await gateway.runCommand(const ['settings', 'list']);
    expect(listed.succeeded, isTrue);
    final list = typedCommandPayload(listed);
    expect(list, isA<LauncherSettingsList>());
    expect(
      (list! as LauncherSettingsList).settings.map((item) => item.key),
      contains('modules.trust-mode'),
    );

    final set = await gateway.runCommand(
      const ['settings', 'set', 'updates.channel', 'beta'],
    );
    expect(set.succeeded, isTrue);
    final view = typedCommandPayload(set);
    expect(view, isA<LauncherSettingView>());
    final setting = view! as LauncherSettingView;
    expect(setting.value, 'beta');
    expect(setting.source, 'store');
  });

  test('a streamed command replays its result and finished frame', () async {
    final id = await gateway.startCommand(const ['commands']);
    final events = await gateway.watchEvents(operationId: id).toList();
    final result = events
        .where((event) => event.hasCommand())
        .map((event) => event.command)
        .single;
    expect(result.succeeded, isTrue);
    expect(result.payloadType, 'LauncherCommandCatalog');
    expect(
      events.where((event) => event.hasFinished()).single.finished.status,
      'succeeded',
    );
    final operations = await gateway.listOperations();
    expect(
      operations.map((operation) => operation.operationId),
      contains(id),
    );
  });

  test('a refusal carries structured diagnostics', () async {
    final result = await gateway.runCommand(
      const ['settings', 'set', 'updates.channel', 'nightly'],
    );
    expect(result.succeeded, isFalse);
    final diagnostic = result.diagnostics.single;
    expect(diagnostic.code, 'SETTINGS_INVALID_VALUE');
    expect(diagnostic.message, contains('not valid'));
  });
}
