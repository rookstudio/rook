import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/command_catalog.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/client_update_card.dart';
import 'package:rook_desktop/src/ui/theme.dart';

const _checkJson = '{"gameId":"eco:test","instanceId":null,'
    '"installedVersion":"9.0.0","availableVersion":"9.1.0","available":true,'
    '"mandatory":true,"summary":"9.1.0 is available",'
    '"source":"hoyoplay","detail":"The official launcher updates before it starts.",'
    '"externalCommand":"rl test update open","changes":[]}';

const _versionsJson = '{"versions":['
    '{"version":"9.1.0","channel":null,"label":"latest","installed":false,'
    '"sizeBytes":null,"source":"official","notes":[]},'
    '{"version":"9.0.0","channel":null,"label":null,"installed":true,'
    '"sizeBytes":null,"source":"installed","notes":[]}]}';

const _verifyJson = '{"gameId":"eco:test","instanceId":null,"complete":false,'
    '"checked":6,"missing":1,"repaired":0,"summary":"one file is missing",'
    '"findings":[{"kind":"missing","message":"The client is missing.",'
    '"path":"Client/Game.exe","repaired":false}],"warnings":[],"checksKind":"presence"}';

class _ClientGateway extends FakeLauncherGateway {
  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    if (argv.isNotEmpty && argv.first == 'game') {
      final operation = switch (argv[1]) {
        'update' when argv.length > 2 => 'update ${argv[2]}',
        'versions' when argv.length > 2 => 'versions ${argv[2]}',
        final other => other,
      };
      return switch (operation) {
        'update check' => CommandResult(
          succeeded: true,
          payloadType: 'GameUpdateCheck',
          schemaVersion: 2,
          payloadJson: _checkJson,
        ),
        'versions list' => CommandResult(
          succeeded: true,
          payloadType: 'LauncherGameVersionList',
          schemaVersion: 2,
          payloadJson: _versionsJson,
        ),
        'verify' => CommandResult(
          succeeded: true,
          payloadType: 'GameVerifyResult',
          schemaVersion: 2,
          payloadJson: _verifyJson,
        ),
        _ => super.runCommand(argv),
      };
    }
    return super.runCommand(argv);
  }
}

void main() {
  testWidgets('The client card reads, lists and hands off through declared commands', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(1400, 1000);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);
    final gateway = _ClientGateway();
    final controller = LauncherController(gateway);
    controller.catalog = [
      const CatalogCommand(
        id: 're.product/test.update.open',
        path: ['test', 'update', 'open'],
        summary: 'Open the official launcher',
        description: '',
        examples: [],
        params: [],
        execution: 'external-handoff',
      ),
    ];
    await tester.pumpWidget(
      PrismApp(
        theme: buildLauncherTheme(),
        home: SingleChildScrollView(
          child: ClientUpdateCard(controller: controller, gameId: 'eco:test'),
        ),
      ),
    );
    await tester.pump();

    expect(find.textContaining('Not checked'), findsOneWidget);

    await tester.tap(find.text('Check update'));
    await tester.pumpAndSettle();
    expect(find.text('MANDATORY'), findsOneWidget);
    expect(find.textContaining('9.0.0'), findsWidgets);
    expect(find.textContaining('The official launcher updates'), findsOneWidget);

    await tester.tap(find.text('Versions'));
    await tester.pumpAndSettle();
    expect(find.textContaining('VERSIONS · 2'), findsOneWidget);
    expect(find.text('INSTALLED'), findsOneWidget);

    await tester.tap(find.text('Verify'));
    await tester.pumpAndSettle();
    expect(find.text('ISSUES'), findsOneWidget);
    expect(find.textContaining('Client/Game.exe'), findsOneWidget);

    await tester.tap(find.text('Open the game launcher'));
    await tester.pumpAndSettle();
    expect(
      gateway.startedCommands.map((argv) => argv.join(' ')),
      contains('test update open'),
    );
  });
}
