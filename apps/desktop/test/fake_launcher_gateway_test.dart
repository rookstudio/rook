import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:relauncher_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:relauncher_desktop/src/backend/launcher_gateway.dart';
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

  _onboardingTests();
  _loaderTests();
  _managementTests();
  _modTests();

  test(
    'runCommand returns a payload and startCommand streams a result',
    () async {
      final gateway = FakeLauncherGateway();
      final list = await gateway.runCommand(['account', 'list']);
      expect(list.succeeded, isTrue);
      expect(list.payloadJson, contains('"accounts"'));

      final command = Completer<CommandResult>();
      final finished = Completer<OperationFinished>();
      final logs = <String>[];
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
      final operation = await gateway.startCommand([
        'account',
        'login',
        'offline',
        '--name',
        'Smoke',
      ]);
      expect(operation, isNotEmpty);
      final result = await command.future.timeout(const Duration(seconds: 5));
      final terminal = await finished.future.timeout(
        const Duration(seconds: 5),
      );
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
    },
  );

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

void _onboardingTests() {
  test('empty backend creates a real local account and instance', () async {
    final gateway = FakeLauncherGateway(seeded: false);
    final account = await gateway.createOfflineAccount('Alex');
    expect(account.username, 'Alex');
    expect(account.offline, isTrue);

    final instance = await gateway.createInstance(
      name: 'Test World',
      gameVersion: '1.21.1',
      accountId: account.id,
    );
    final overview = await gateway.getOverview();
    final game = overview.games.firstWhere(
      (game) => game.id == 'eco:minecraft',
    );

    expect(instance.id, 'test-world');
    expect(instance.selected, isTrue);
    expect(overview.accounts.length, 1);
    expect(overview.selectedAccountId, account.id);
    expect(game.selectedInstanceId, instance.id);
    expect(game.instances.single.name, 'Test World');
    expect(game.instances.single.installed, isFalse);

    await gateway.dispose();
  });
}

void _loaderTests() {
  test('loader catalog and modded instance creation', () async {
    final gateway = FakeLauncherGateway(seeded: false);
    final catalog = await gateway.listLoaderVersions(
      loader: 'fabric',
      minecraft: '1.21.1',
    );
    final recommended = catalog.versions.firstWhere(
      (version) => version.recommended,
    );

    expect(catalog.loader, 'fabric');
    expect(catalog.minecraft, '1.21.1');
    expect(recommended.version, '0.20.1');
    expect(recommended.supported, isTrue);

    final account = await gateway.createOfflineAccount('Alex');
    final instance = await gateway.createInstance(
      name: 'Fabric Lab',
      gameVersion: '1.21.1',
      loader: 'fabric',
      loaderVersion: recommended.version,
      accountId: account.id,
    );
    expect(instance.loader.name, 'Fabric');
    expect(instance.loader.version, '0.20.1');
    await gateway.dispose();
  });
}

void _managementTests() {
  test('instances can be selected and deleted', () async {
    final gateway = FakeLauncherGateway();
    final selected = await gateway.selectInstance('fabric-lab');
    expect(selected.selected, isTrue);
    var overview = await gateway.getOverview();
    expect(
      overview.games
          .firstWhere((game) => game.id == 'eco:minecraft')
          .selectedInstanceId,
      'fabric-lab',
    );

    await expectLater(
      gateway.deleteInstance('fabric-lab', confirmed: false),
      throwsA(isA<LauncherException>()),
    );
    expect(await gateway.deleteInstance('fabric-lab', confirmed: true), isTrue);
    overview = await gateway.getOverview();
    expect(
      overview.games
          .expand((game) => game.instances)
          .any((instance) => instance.id == 'fabric-lab'),
      isFalse,
    );
    await gateway.dispose();
  });
}

void _modTests() {
  test('mods can be searched, added, toggled and removed', () async {
    final gateway = FakeLauncherGateway();
    final results = await gateway.searchMods(
      instanceId: 'fabric-lab',
      query: 'sodium',
    );
    expect(results.mods.any((hit) => hit.projectId == 'sodium'), isTrue);

    final addOperation = await gateway.addMod(
      instanceId: 'fabric-lab',
      provider: 'modrinth',
      projectId: 'sodium',
    );
    expect(addOperation, contains('mod-add'));
    var mods = await gateway.listMods('fabric-lab');
    final sodium = mods.mods.single;
    expect(sodium.enabled, isTrue);
    expect(sodium.version, isNotEmpty);

    await gateway.setModEnabled(
      instanceId: 'fabric-lab',
      provider: sodium.provider,
      projectId: sodium.projectId,
      enabled: false,
    );
    mods = await gateway.listMods('fabric-lab');
    expect(mods.mods.single.enabled, isFalse);

    expect(await gateway.updateMods('fabric-lab'), contains('mod-update'));
    await gateway.removeMod(
      instanceId: 'fabric-lab',
      provider: sodium.provider,
      projectId: sodium.projectId,
    );
    mods = await gateway.listMods('fabric-lab');
    expect(mods.mods, isEmpty);
    await gateway.dispose();
  });
}
