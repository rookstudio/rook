import 'dart:convert';

import 'package:fixnum/fixnum.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:relauncher_desktop/src/domain/overview.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';

void main() {
  test('overview parses from the command result data', () {
    final data = jsonDecode('''
      {
        "succeeded": true,
        "schemaVersion": 1,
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
                  "loader": null,
                  "selected": true,
                  "installed": true,
                  "pendingInstall": false,
                  "accountId": "offline:steve",
                  "java": {"mode": "Automatic", "target": null, "requiredMajor": 21},
                  "launch": null
                }
              ],
              "capabilities": {
                "contributesInstances": true,
                "usesAccounts": true,
                "hasMods": true,
                "managesInstall": true,
                "managesLaunch": true,
                "externalStore": null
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

    expect(overview.schemaVersion, 1);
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
    expect(instance.loader.name, isEmpty);
    expect(instance.java.requiredMajor, 21);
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

  test('instance parses the java policy and launch settings', () {
    final instance = Instance.fromJson(const {
      'id': 'main',
      'java': {'mode': 'Managed', 'requiredMajor': 21},
      'launch': {
        'minimumMemoryMiB': 512,
        'maximumMemoryMiB': 4096,
        'window': {'width': 1280, 'height': 720},
        'server': {'address': 'example.invalid', 'port': 25565},
        'extraJvmArguments': ['-XX:+UseG1GC'],
        'environmentVariables': {'A': 'B'},
      },
    });

    expect(instance.java.mode, 'Managed');
    expect(instance.java.requiredMajor, 21);
    expect(instance.launch.maximumMemoryMiB, 4096);
    expect(instance.launch.window.width, 1280);
    expect(instance.launch.window.fullscreen, isFalse);
    expect(instance.launch.server.port, 25565);
    expect(instance.launch.environmentVariables['A'], 'B');
    expect(instance.loader.name, isEmpty);
  });
}
