import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:rook_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';

import 'support/demo_launcher_gateway.dart';

void main() {
  test('overview reports modules and their capabilities', () async {
    final gateway = DemoLauncherGateway();
    final overview = await gateway.getOverview();

    expect(overview.accounts.single.username, 'Steve');
    expect(overview.games.length, 3);
    final minecraft = overview.games.firstWhere(
      (game) => game.id == 'eco:minecraft',
    );
    expect(minecraft.capabilities.contributesInstances, isTrue);
    expect(minecraft.capabilities.usesAccounts, isTrue);
    expect(minecraft.capabilities.hasMods, isTrue);
    expect(minecraft.capabilities.managesInstall, isTrue);
    expect(minecraft.capabilities.canLaunch, isTrue);
    expect(minecraft.capabilities.supervisesProcess, isTrue);
    expect(minecraft.capabilities.externalStores, isEmpty);
    expect(minecraft.instances.length, 2);
    expect(minecraft.instances.first.facts['java'], 'Automatic · Java 21');
    expect(minecraft.instances.last.facts['loader'], 'Fabric 0.16.10');
    final sunrise = overview.games.firstWhere(
      (game) => game.id == 'eco:sunrise',
    );
    expect(sunrise.capabilities.contributesInstances, isFalse);
    expect(sunrise.capabilities.usesAccounts, isTrue);
    expect(sunrise.capabilities.hasMods, isTrue);
    expect(sunrise.capabilities.managesInstall, isTrue);
    expect(sunrise.capabilities.canLaunch, isTrue);
    expect(sunrise.capabilities.supervisesProcess, isTrue);
    expect(sunrise.instances, isEmpty);
    final terraria = overview.games.firstWhere(
      (game) => game.id == 'eco:terraria',
    );
    expect(terraria.capabilities.contributesInstances, isFalse);
    expect(terraria.capabilities.usesAccounts, isFalse);
    expect(terraria.capabilities.hasMods, isTrue);
    expect(terraria.capabilities.managesInstall, isFalse);
    expect(terraria.capabilities.canLaunch, isTrue);
    expect(terraria.capabilities.supervisesProcess, isFalse);
    expect(terraria.capabilities.externalStores, ['steam']);
    expect(terraria.installState, 'installed');
    expect(terraria.hasInstallEvidence(), isTrue);
    expect(terraria.installEvidence!.source, 'steam-appmanifest');
    expect(terraria.installEvidence!.buildId, '26902183');
    expect(terraria.instances, isEmpty);
    expect(terraria.selectedInstanceId, isEmpty);
    await gateway.dispose();
  });

  test(
    'runCommand returns the declaration catalog and account payload',
    () async {
      final gateway = DemoLauncherGateway();
      final commands = await gateway.runCommand(['commands']);
      expect(commands.succeeded, isTrue);
      expect(commands.payloadJson, contains('"commands"'));
      expect(commands.payloadJson, contains('terraria world list'));

      final accounts = await gateway.runCommand(['account', 'list']);
      expect(accounts.succeeded, isTrue);
      expect(accounts.payloadJson, contains('"accounts"'));
      expect(accounts.fields.single.value, contains('Steve'));
      await gateway.dispose();
    },
  );

  test('startCommand streams a log, result and finished event', () async {
    final gateway = FakeLauncherGateway(
      commandStep: const Duration(milliseconds: 5),
    );
    final logs = <String>[];
    final command = Completer<CommandResult>();
    final finished = Completer<OperationFinished>();
    final subscription = gateway.watchEvents().listen((event) {
      switch (event.whichKind()) {
        case Event_Kind.log:
          logs.add(event.log.message);
        case Event_Kind.command:
          command.complete(event.command);
        case Event_Kind.finished:
          finished.complete(event.finished);
        default:
          break;
      }
    });
    final id = await gateway.startCommand([
      'account',
      'login',
      'offline',
      '--name',
      'Smoke',
    ]);
    final result = await command.future.timeout(const Duration(seconds: 5));
    final terminal = await finished.future.timeout(const Duration(seconds: 5));
    expect(id, isNotEmpty);
    expect(result.succeeded, isTrue);
    expect(terminal.status, 'succeeded');
    expect(logs, contains(contains('Running rl account login offline')));
    final overview = await gateway.getOverview();
    expect(
      overview.accounts.any((account) => account.username == 'Smoke'),
      isTrue,
    );
    await subscription.cancel();
    await gateway.dispose();
  });

  test('cancel terminates a running command', () async {
    final gateway = FakeLauncherGateway(
      commandStep: const Duration(seconds: 30),
    );
    final finished = Completer<OperationFinished>();
    final subscription = gateway.watchEvents().listen((event) {
      if (event.whichKind() == Event_Kind.finished) {
        finished.complete(event.finished);
      }
    });
    final id = await gateway.startCommand(['plugin', 'list']);
    expect(await gateway.cancelOperation(id), isTrue);
    final terminal = await finished.future.timeout(const Duration(seconds: 2));
    expect(terminal.status, 'cancelled');
    await subscription.cancel();
    await gateway.dispose();
  });

  test('listOperations reports running then finished, newest first', () async {
    final gateway = FakeLauncherGateway(
      commandStep: const Duration(milliseconds: 5),
    );
    final first = await gateway.startCommand(['plugin', 'list']);
    var operations = await gateway.listOperations();
    expect(operations.single.operationId, first);
    expect(operations.single.status, 'running');
    expect(operations.single.label, 'rl plugin list');

    await Future<void>.delayed(const Duration(milliseconds: 30));
    operations = await gateway.listOperations();
    expect(operations.single.status, 'succeeded');
    expect(operations.single.finishedAtMs.toInt(), greaterThan(0));
    expect(operations.single.lastSequence.toInt(), greaterThan(0));

    final second = await gateway.startCommand(['journal', 'show']);
    await Future<void>.delayed(const Duration(milliseconds: 30));
    operations = await gateway.listOperations();
    expect(operations.first.operationId, second);
    expect(operations.last.operationId, first);
    expect(operations.first.status, 'succeeded');
    await gateway.dispose();
  });

  test('watchEvents replays a retained finished operation by id', () async {
    final gateway = FakeLauncherGateway(
      commandStep: const Duration(milliseconds: 5),
    );
    final id = await gateway.startCommand(['terraria', 'world', 'list']);
    await Future<void>.delayed(const Duration(milliseconds: 30));

    final events = <Event>[];
    final finished = Completer<OperationFinished>();
    final subscription = gateway
        .watchEvents(operationId: id, afterSequence: 0)
        .listen((event) {
          events.add(event);
          if (event.whichKind() == Event_Kind.finished) {
            finished.complete(event.finished);
          }
        });
    final terminal = await finished.future.timeout(const Duration(seconds: 2));
    expect(terminal.status, 'succeeded');
    expect(
      events.map((event) => event.whichKind()),
      containsAll([Event_Kind.log, Event_Kind.command, Event_Kind.finished]),
    );
    await subscription.cancel();
    await gateway.dispose();
  });

  test('controller follows a live operation and reconnects after terminal', () async {
    final gateway = FakeLauncherGateway(
      commandStep: const Duration(milliseconds: 80),
    );
    final id = await gateway.startCommand(['terraria', 'world', 'list']);
    final first = LauncherController(gateway);
    await first.attachOperation(id);
    await Future<void>.delayed(const Duration(milliseconds: 25));
    expect(first.logs, isNotEmpty);

    for (var attempt = 0; attempt < 100; attempt++) {
      if (!first.operationRunning) break;
      await Future<void>.delayed(const Duration(milliseconds: 5));
    }
    expect(first.operationStatus, 'succeeded');
    expect(first.lastCommand, isNotNull);

    final reconnected = LauncherController(gateway);
    await reconnected.attachOperation(id);
    for (var attempt = 0; attempt < 100; attempt++) {
      if (!reconnected.operationRunning) break;
      await Future<void>.delayed(const Duration(milliseconds: 5));
    }
    expect(reconnected.operationStatus, 'succeeded');
    expect(reconnected.lastCommand, isNotNull);
    first.dispose();
    reconnected.dispose();
    await gateway.dispose();
  });

  test(
    'controller attaches to a retained finished operation and ends terminal',
    () async {
      final gateway = FakeLauncherGateway(
        commandStep: const Duration(milliseconds: 5),
      );
      final id = await gateway.startCommand(['terraria', 'world', 'list']);
      await Future<void>.delayed(const Duration(milliseconds: 30));

      final controller = LauncherController(gateway);
      await controller.attachOperation(id);
      for (var attempt = 0; attempt < 100; attempt++) {
        if (!controller.operationRunning) break;
        await Future<void>.delayed(const Duration(milliseconds: 5));
      }

      expect(controller.lastInstanceName, 'rl terraria world list');
      expect(controller.commandLabel, 'rl terraria world list');
      expect(controller.operationStatus, 'succeeded');
      expect(controller.operationRunning, isFalse);
      expect(controller.operations.single.operationId, id);
      controller.dispose();
    },
  );
}
