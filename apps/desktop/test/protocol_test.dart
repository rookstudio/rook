import 'dart:convert';

import 'package:fixnum/fixnum.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';

void main() {
  test('overview parses from the command result data', () {
    final data = jsonDecode('''
      {
        "succeeded": true,
        "schemaVersion": 2,
        "payload": {
          "accounts": [
            {
              "id": "offline:steve",
              "provider": "offline",
              "username": "Steve",
              "profileId": null,
              "offline": true,
              "selected": true,
              "expiresAt": null
            }
          ],
          "selectedAccountId": "offline:steve",
          "games": [
            {
              "id": "eco:minecraft",
              "displayName": "Minecraft",
              "ready": true,
              "summary": "Ready",
              "next": null,
              "steps": [
                {"label": "Account", "done": true, "command": null}
              ],
              "selectedAccountId": "offline:steve",
              "selectedInstanceId": "main",
              "instances": [
                {
                  "id": "main",
                  "name": "Main",
                  "gameId": "eco:minecraft",
                  "gameVersion": "1.21.1",
                  "selected": true,
                  "installed": true,
                  "pendingInstall": false,
                  "accountId": "offline:steve",
                  "facts": {
                    "loader": "Fabric 0.16.10",
                    "java": "Automatic · Java 21",
                    "memory": "4096 MiB"
                  },
                  "image": null
                }
              ],
              "capabilities": {
                "contributesInstances": true,
                "usesAccounts": true,
                "hasMods": true,
                "managesInstall": true,
                "canLaunch": true,
                "supervisesProcess": true,
                "externalStores": []
              },
              "installState": "installed",
              "installDetail": null,
              "installEvidence": {
                "source": "steam-appmanifest",
                "buildId": "26902183",
                "updatedAt": "2026-11-20T12:00:00+00:00"
              }
            }
          ]
        }
      }
    ''');

    final overview = Overview.fromJson(data);

    expect(overview.schemaVersion, 2);
    expect(overview.accounts.single.offline, isTrue);
    expect(overview.accounts.single.selected, isTrue);
    expect(overview.selectedAccountId, 'offline:steve');
    final game = overview.games.single;
    expect(game.name, 'Minecraft');
    expect(game.steps.single.done, isTrue);
    expect(game.capabilities.contributesInstances, isTrue);
    expect(game.hasInstallEvidence(), isTrue);
    expect(game.installEvidence!.buildId, '26902183');
    final instance = game.instances.single;
    expect(instance.id, 'main');
    expect(instance.gameVersion, '1.21.1');
    expect(instance.loaderLabel, 'Fabric 0.16.10');
    expect(instance.javaLabel, 'Automatic · Java 21');
    expect(instance.facts['memory'], '4096 MiB');
    expect(game.selectedInstanceId, 'main');
  });

  test('an overview with no payload decodes to empty state', () {
    final overview = Overview.fromJson(const {'succeeded': true});

    expect(overview.accounts, isEmpty);
    expect(overview.games, isEmpty);
    expect(overview.selectedAccountId, isEmpty);
  });

  test('handshake states the protocol and data schema', () {
    final hello = HelloResponse(
      protocolVersion: 1,
      daemonVersion: 'fake-0.1.0',
      schemaVersion: 1,
    );

    final decoded = HelloResponse.fromBuffer(hello.writeToBuffer());

    expect(decoded.protocolVersion, 1);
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

  test('instance parses neutral facts and keeps unknown tokens', () {
    final instance = Instance.fromJson(const {
      'id': 'main',
      'facts': {
        'loader': 'NeoForge 21.1.80',
        'java': 'Managed 21',
        'memory': '8192 MiB',
        'branch': 'experimental',
      },
      'image': {'role': 'cover', 'source': '/art/main.png'},
    });

    expect(instance.loaderLabel, 'NeoForge 21.1.80');
    expect(instance.javaLabel, 'Managed 21');
    expect(instance.facts['memory'], '8192 MiB');
    expect(instance.facts['branch'], 'experimental');
    expect(instance.imagePath, '/art/main.png');
  });

  test('instances without a loader stay neutral outside Minecraft', () {
    final instance = Instance.fromJson(const {
      'id': 'profile-1',
      'gameId': 'eco:other',
      'gameVersion': '1.0',
      'facts': {'build': '120'},
    });

    expect(instance.loaderLabel, isEmpty);
    expect(instance.facts['build'], '120');
  });

  test('a game decodes its selected subject and neutral facts', () {
    final game = Game.fromJson(const {
      'id': 'eco:relay',
      'displayName': 'Relay Ops',
      'selectedSubject': {
        'kind': 'server',
        'id': 'eu-1',
        'displayName': 'EU One',
      },
      'facts': {'engine': 'Relay 1.0', 'branch': 'stable'},
      'futureKey': {'nested': true},
    });

    expect(game.selectedSubject!.kind, 'server');
    expect(game.selectedSubject!.id, 'eu-1');
    expect(game.selectedSubject!.displayName, 'EU One');
    expect(game.facts['engine'], 'Relay 1.0');
    expect(game.facts['branch'], 'stable');

    final copy = game.copy();
    expect(copy.selectedSubject!.displayName, 'EU One');
    expect(copy.facts['engine'], 'Relay 1.0');
  });

  test('a subject without a display name keeps its id', () {
    final game = Game.fromJson(const {
      'selectedSubject': {'kind': 'profile', 'id': 'slot-2'},
    });

    expect(game.selectedSubject!.kind, 'profile');
    expect(game.selectedSubject!.id, 'slot-2');
    expect(game.selectedSubject!.displayName, isEmpty);
  });

  test('malformed subjects and facts stay harmless', () {
    final game = Game.fromJson(const {
      'selectedSubject': 'not-a-map',
      'facts': {'known': '1', 'number': 3, 'null': null},
    });

    expect(game.selectedSubject, isNull);
    expect(game.facts, {'known': '1'});

    final missing = Game.fromJson(null);
    expect(missing.selectedSubject, isNull);
    expect(missing.facts, isEmpty);
  });
}
