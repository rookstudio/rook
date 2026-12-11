import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:rook_desktop/src/backend/grpc_launcher_gateway.dart';
import 'package:rook_desktop/src/domain/library.dart';
import 'package:rook_desktop/src/state/command_data.dart';

/// Real library acceptance: scripts/check-library-desktop.sh builds the optional
/// module, starts the real daemon with it and enables this suite. It is skipped
/// in a plain `flutter test` or the transport-only integration run.
const _enabled = bool.fromEnvironment('RL_LIBRARY_INTEGRATION');
const _port = int.fromEnvironment('RL_TEST_PORT', defaultValue: 47654);
const _gameId = 'desktop-itest';

void main() {
  if (!_enabled || Platform.environment['RL_LIBRARY_INTEGRATION'] != '1') {
    return;
  }

  late GrpcLauncherGateway gateway;
  setUpAll(() async {
    gateway = GrpcLauncherGateway(port: _port);
    await gateway.runCommand(const ['library', 'remove', _gameId, '--yes']);
    final added = await gateway.runCommand(const [
      'library',
      'add',
      _gameId,
      '--name',
      'Desktop integration',
      '--executable',
      '/bin/sleep',
      '--args',
      '2',
    ]);
    expect(
      added.succeeded,
      isTrue,
      reason: [
        added.error,
        for (final diagnostic in added.diagnostics)
          '${diagnostic.code}: ${diagnostic.message}',
      ].join(' '),
    );
  });
  tearDownAll(() async {
    await gateway.runCommand(const ['library', 'remove', _gameId, '--yes']);
    gateway.dispose();
  });

  test(
    'library payloads and a background launch cross the real daemon',
    () async {
      final catalog = await gateway.runCommand(const ['commands']);
      expect(catalog.succeeded, isTrue, reason: catalog.error);
      final catalogJson = decodeJsonObject(catalog.payloadJson);
      expect(catalogJson, isNotNull);
      final commands = (catalogJson!['commands'] as List)
          .whereType<Map<String, dynamic>>()
          .map((entry) => (entry['path'] as List?)?.join(' ') ?? '')
          .toList();
      expect(commands, contains('library list'));
      expect(commands, contains('library play'));

      final listed = await gateway.runCommand(const [
        'library',
        'list',
        '--include-hidden',
      ]);
      expect(listed.succeeded, isTrue, reason: listed.error);
      final library = LocalLibrary.fromJson(
        decodeJsonObject(listed.payloadJson),
      );
      expect(library.games.map((game) => game.id), contains(_gameId));

      final status = await gateway.runCommand(const [
        'library',
        'status',
        _gameId,
      ]);
      expect(status.succeeded, isTrue, reason: status.error);
      final statusJson = decodeJsonObject(status.payloadJson);
      expect(statusJson, isNotNull);
      final detail = LocalLibraryDetail.fromJson(statusJson!);
      expect(detail.ready, isTrue, reason: detail.summary);
      expect(detail.profiles, hasLength(1));

      final operation = await gateway.startCommand(const [
        'library',
        'play',
        _gameId,
        '--allow-launch',
        '--background',
      ]);
      final events = await gateway.watchEvents(operationId: operation).toList();
      final result = events
          .where((event) => event.hasCommand())
          .map((event) => event.command)
          .single;
      expect(result.succeeded, isTrue, reason: result.error);
      final launched = decodeJsonObject(result.payloadJson);
      expect(launched, isNotNull);
      expect(launched!['supervised'], isFalse);
      expect(launched['processId'], isA<String>());
      expect(launched['operationId'], isA<String>());

      await _waitFor(() async {
        // The daemon's play-time reconciler runs on a 30-second tick; the manual repair path
        // settles the detached session immediately so the acceptance does not wait a tick.
        await gateway.runCommand(const ['stats', 'repair']);
        final current = await gateway.runCommand(const [
          'library',
          'status',
          _gameId,
        ]);
        if (!current.succeeded) return false;
        final currentJson = decodeJsonObject(current.payloadJson);
        if (currentJson == null) return false;
        final value = LocalLibraryDetail.fromJson(currentJson);
        return value.launchCount >= 1 && value.playtimeSeconds >= 1;
      });
    },
  );
}

Future<void> _waitFor(Future<bool> Function() check) async {
  final deadline = DateTime.now().add(const Duration(seconds: 10));
  while (DateTime.now().isBefore(deadline)) {
    if (await check()) return;
    await Future<void>.delayed(const Duration(milliseconds: 200));
  }
  fail('the background launch did not record playtime within 10 seconds');
}
