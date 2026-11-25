import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:relauncher_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';

void main() {
  test('install emits progress and promotes the instance', () async {
    final gateway = FakeLauncherGateway(
      installStep: const Duration(milliseconds: 5),
    );
    final finished = Completer<OperationFinished>();
    final subscription = gateway.watchEvents().listen((event) {
      if (event.whichKind() == Event_Kind.finished) {
        finished.complete(event.finished);
      }
    });

    final plan = await gateway.planInstall('fabric-lab');
    final operation = await gateway.startInstall(
      plan: plan,
      allowSources: plan.sources.map((source) => source.prefix).toSet(),
      allowAllSources: false,
    );
    final terminal = await finished.future.timeout(const Duration(seconds: 5));
    final overview = await gateway.getOverview();
    final instance = overview.games
        .expand((game) => game.instances)
        .firstWhere((candidate) => candidate.id == 'fabric-lab');

    expect(operation, isNotEmpty);
    expect(terminal.status, 'succeeded');
    expect(instance.installed, isTrue);
    expect(overview.games.first.ready, isTrue);

    await subscription.cancel();
    await gateway.dispose();
  });

  test('cancel terminates an install without promoting it', () async {
    final gateway = FakeLauncherGateway(
      installStep: const Duration(milliseconds: 30),
    );
    final terminal = Completer<OperationFinished>();
    final subscription = gateway.watchEvents().listen((event) {
      if (event.whichKind() == Event_Kind.finished) {
        terminal.complete(event.finished);
      }
    });

    final plan = await gateway.planInstall('fabric-lab');
    final operation = await gateway.startInstall(
      plan: plan,
      allowSources: {'https://piston-meta.mojang.com/'},
      allowAllSources: false,
    );
    expect(await gateway.cancelOperation(operation), isTrue);

    final result = await terminal.future.timeout(const Duration(seconds: 2));
    final overview = await gateway.getOverview();
    final instance = overview.games
        .expand((game) => game.instances)
        .firstWhere((candidate) => candidate.id == 'fabric-lab');

    expect(result.status, 'cancelled');
    expect(instance.installed, isFalse);

    await subscription.cancel();
    await gateway.dispose();
  });
}
