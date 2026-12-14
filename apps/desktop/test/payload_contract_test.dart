import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:rook_desktop/src/domain/payloads.g.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/command_data.dart';

CommandResult result({
  required String type,
  required int version,
  required Object payload,
}) =>
    CommandResult(
      succeeded: true,
      payloadType: type,
      schemaVersion: version,
      payloadJson: jsonEncode(payload),
    );

void main() {
  test('a built-in payload decodes to its generated model', () {
    final decoded = typedCommandPayload(result(
      type: 'LauncherAccountList',
      version: 2,
      payload: {
        'accounts': [
          {
            'id': 'offline:alice',
            'provider': 'offline',
            'username': 'alice',
            'offline': true,
            'selected': true,
          },
        ],
        'selectedAccountId': 'offline:alice',
      },
    ));

    expect(decoded, isA<LauncherAccountList>());
    final list = decoded! as LauncherAccountList;
    expect(list.selectedAccountId, 'offline:alice');
    expect(list.accounts.single.username, 'alice');
    expect(list.accounts.single.offline, isTrue);
  });

  test('overview decodes games and neutral instance facts', () {
    final decoded = typedCommandPayload(result(
      type: 'LauncherOverview',
      version: 2,
      payload: {
        'accounts': const [],
        'selectedAccountId': null,
        'games': [
          {
            'id': 'eco:minecraft',
            'displayName': 'Minecraft',
            'ready': true,
            'summary': 'Ready',
            'next': null,
            'steps': const [],
            'instances': [
              {
                'id': 'main',
                'name': 'Main',
                'gameId': 'eco:minecraft',
                'gameVersion': '1.21.1',
                'selected': true,
                'installed': true,
                'pendingInstall': false,
                'accountId': null,
                'facts': {'loader': 'Fabric 0.16.10', 'memory': '4096 MiB'},
                'image': null,
              },
            ],
            'selectedInstanceId': 'main',
            'selectedAccountId': null,
            'capabilities': {
              'contributesInstances': true,
              'usesAccounts': false,
              'hasMods': true,
              'managesInstall': true,
              'canLaunch': true,
              'supervisesProcess': true,
              'externalStores': const [],
            },
            'installState': 'installed',
            'installDetail': null,
            'installEvidence': null,
            'image': null,
          },
        ],
      },
    ));

    expect(decoded, isA<LauncherOverview>());
    final overview = decoded! as LauncherOverview;
    final game = overview.games.single;
    expect(game, isA<LauncherGameView>());
    expect(game.selectedInstanceId, 'main');
    expect(game.capabilities.hasMods, isTrue);
    expect(game.installState, 'installed');
    final instance = game.instances.single;
    expect(instance.gameVersion, '1.21.1');
    expect(instance.facts['loader'], 'Fabric 0.16.10');
    expect(instance.facts['memory'], '4096 MiB');
  });

  test('a newer built-in schema is refused, not coerced', () {
    expect(
      () => typedCommandPayload(result(
        type: 'LauncherAccountList',
        version: 99,
        payload: const {'accounts': []},
      )),
      throwsA(isA<PayloadContractException>()),
    );
  });

  test('an official module payload decodes from the generated union', () {
    final decoded = typedCommandPayload(result(
      type: 'TerrariaStatus',
      version: payloadSchemaVersions['TerrariaStatus']!,
      payload: const {'installed': true},
    ));
    expect(decoded, isA<TerrariaStatus>());
  });

  test('an unknown module payload stays raw', () {
    final decoded = typedCommandPayload(result(
      type: 'ExampleModulePayload',
      version: 1,
      payload: const {'installed': true},
    ));
    expect(decoded, isA<Map<String, dynamic>>());
    expect((decoded! as Map<String, dynamic>)['installed'], isTrue);
  });

  test('generated schema versions cover every root', () {
    expect(payloadSchemaVersions, isNotEmpty);
    for (final version in payloadSchemaVersions.values) {
      expect(version, greaterThanOrEqualTo(1));
    }
  });
}
