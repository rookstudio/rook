import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:relauncher_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';

void main() {
  test('overview reports modules and the instance model flag', () async {
    final gateway = FakeLauncherGateway();
    final overview = await gateway.getOverview();

    expect(overview.accounts.single.username, 'Steve');
    expect(overview.games.length, 3);
    final minecraft = overview.games.firstWhere(
      (game) => game.id == 'eco:minecraft',
    );
    expect(minecraft.tracksInstances, isTrue);
    expect(minecraft.instances.length, 2);
    final sunrise = overview.games.firstWhere(
      (game) => game.id == 'eco:sunrise',
    );
    expect(sunrise.tracksInstances, isFalse);
    expect(overview.games.any((game) => game.id == 'eco:terraria'), isTrue);
    await gateway.dispose();
  });

  test(
    'runCommand returns the declaration catalog and account payload',
    () async {
      final gateway = FakeLauncherGateway();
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
}
