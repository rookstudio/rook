import 'dart:convert';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:rook_desktop/src/domain/payloads.g.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/localizations.dart';
import 'package:rook_desktop/src/ui/mods_panel.dart';
import 'package:rook_desktop/src/ui/theme.dart';

/// A profile whose first two rows are active in a known order and whose third
/// row is disabled, so a toggle and a reorder both change what the panel shows.
const _profileJson = '{"gameId":"eco:test","instanceId":"main","displayName":"Main",'
    '"gameVersion":"1.21.1","policy":{"install":"latest-compatible","pack":"exact",'
    '"resolveDependencies":true,"checkUpdates":true},"sources":[],"hasPack":false,'
    '"warnings":[],"conflicts":[{"packageId":"eco:test:beta","kind":"missing",'
    '"message":"Beta needs a library that is not installed."}],'
    '"edit":{"enabled":true,"order":true,"sort":true},'
    '"entries":['
    '{"id":"eco:test:alpha","name":"Alpha","kind":"mod","version":"1.0.0",'
    '"source":"modrinth","enabled":true,"pinned":false,"dependencies":[],"facts":{},'
    '"order":0},'
    '{"id":"eco:test:beta","name":"Beta","kind":"mod","version":"2.0.0",'
    '"source":"modrinth","enabled":true,"pinned":false,"dependencies":[],"facts":{},'
    '"order":1},'
    '{"id":"eco:test:gamma","name":"Gamma","kind":"mod","version":null,'
    '"source":"local","enabled":false,"pinned":false,"dependencies":[],"facts":{},'
    '"order":null}]}';

class _ModsGateway extends FakeLauncherGateway {
  final List<List<String>> commands = [];

  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    if (argv.isNotEmpty && argv.first == 'content') {
      commands.add(List<String>.from(argv));
      if (argv.length >= 2 && argv[1] == 'disable') {
        return CommandResult(
          succeeded: true,
          fields: [CommandField(label: 'Entries', value: '3')],
          payloadType: 'ContentProfile',
          schemaVersion: 2,
          payloadJson: _profileJson.replaceFirst(
            '"source":"modrinth","enabled":true,"pinned":false,"dependencies":[],"facts":{},'
            '"order":1}',
            '"source":"modrinth","enabled":false,"pinned":false,"dependencies":[],"facts":{},'
            '"order":null}',
          ),
        );
      }
      if (argv.length >= 2 && argv[1] == 'list') {
        return CommandResult(
          succeeded: true,
          payloadType: 'LauncherContentProfileList',
          schemaVersion: 2,
          payloadJson: '{"profiles":[$_profileJson]}',
        );
      }
    }
    return super.runCommand(argv);
  }
}

void main() {
  _installPlanTests();

  test('orderWith moves a row in front of its target', () {
    expect(orderWith(['a', 'b', 'c', 'd'], 'd', 'b'), ['a', 'd', 'b', 'c']);
    expect(orderWith(['a', 'b', 'c', 'd'], 'b', 'c'), ['a', 'b', 'c', 'd']);
    expect(orderWith(['a', 'b', 'c'], 'a', null), ['b', 'c', 'a']);
    expect(orderWith(['a'], 'missing', null), ['a']);
  });

  testWidgets('Mod panel toggles through the neutral content surface', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(1200, 900);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);
    final gateway = _ModsGateway();
    final controller = LauncherController(gateway);
    var current = ContentProfile.fromJson(
      (_json(_profileJson)),
    );
    await tester.pumpWidget(
      PrismApp(
        theme: buildLauncherTheme(),
        home: StatefulBuilder(
          builder: (context, setState) => SingleChildScrollView(
            child: ModsPanel(
              controller: controller,
              profile: current,
              onChanged: (updated) => setState(() => current = updated),
            ),
          ),
        ),
      ),
    );
    await tester.pump(const Duration(milliseconds: 300));

    expect(find.text('Alpha'), findsOneWidget);
    expect(find.text('Beta'), findsOneWidget);
    expect(
      find.textContaining('Beta needs a library that is not installed.'),
      findsWidgets,
    );
    expect(find.text('#1'), findsOneWidget);

    // Every row owns a switch; Beta is the second active row.
    expect(find.byType(Switch), findsNWidgets(3));
    await tester.tap(find.byType(Switch).at(1));
    await tester.pump(const Duration(milliseconds: 400));

    expect(gateway.commands, isNotEmpty);
    expect(
      gateway.commands.first,
      [
        'content',
        'disable',
        'eco:test:beta',
        '--instance',
        'main',
        '--game',
        'eco:test',
        '--yes',
      ],
    );
    expect(current.entries[1].enabled, isFalse);
  });
}

Map<String, dynamic> _json(String text) {
  final decoded = jsonDecode(text);
  return decoded is Map<String, dynamic> ? decoded : const {};
}

class _PlanGateway extends FakeLauncherGateway {
  final List<List<String>> started = [];
  final List<List<String>> ran = [];

  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    if (argv.length >= 2 && argv[0] == 'content' && argv[1] == 'search') {
      ran.add(List<String>.from(argv));
      return CommandResult(
        succeeded: true,
        payloadType: 'LauncherContentPackageList',
        schemaVersion: 2,
        payloadJson: jsonEncode({
          'packages': [
            {'id': 'modrinth:sodium', 'name': 'Sodium', 'kind': 'mod'},
          ],
        }),
      );
    }
    if (argv.length >= 2 && argv[0] == 'content' && argv[1] == 'plan') {
      ran.add(List<String>.from(argv));
      return CommandResult(
        succeeded: true,
        payloadType: 'ContentResolution',
        schemaVersion: 2,
        payloadJson: jsonEncode({
          'canApply': true,
          'packages': [
            {'id': 'modrinth:sodium', 'name': 'Sodium', 'version': '1.0.0'},
            {'id': 'modrinth:lithium', 'name': 'Lithium', 'version': '2.0.0'},
          ],
          'conflicts': [],
          'warnings': <String>[],
        }),
      );
    }
    return super.runCommand(argv);
  }

  @override
  Future<String> startCommand(List<String> argv) async {
    started.add(List<String>.from(argv));
    return 'install-op';
  }
}

void _installPlanTests() {
  testWidgets('Add mod resolves a full plan before starting install', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(1200, 1000);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);
    final gateway = _PlanGateway();
    final controller = LauncherController(gateway);
    final profile = ContentProfile.fromJson(_json(_profileJson));
    await tester.pumpWidget(
      PrismApp(
        theme: buildLauncherTheme(),
        localizationsDelegates: const [LauncherUiDelegate()],
        builder: (context, child) => ViewScope(
          size: const Size(1200, 1000),
          isMobile: false,
          child: child ?? const SizedBox.shrink(),
        ),
        home: SingleChildScrollView(
          child: ModsPanel(
            controller: controller,
            profile: profile,
            onChanged: (_) {},
          ),
        ),
      ),
    );
    await tester.pump(const Duration(milliseconds: 300));

    await tester.tap(find.text('Add mod'));
    await tester.pumpAndSettle();
    await tester.enterText(find.byType(EditableText), 'sodium');
    await tester.tap(find.text('Search'));
    await tester.pumpAndSettle();
    expect(gateway.started, isEmpty);

    await tester.tap(find.text('Review'));
    await tester.pumpAndSettle();
    expect(find.textContaining('2 package(s)'), findsWidgets);
    expect(gateway.ran.map((argv) => argv[1]), contains('plan'));
    expect(gateway.started, isEmpty);

    await tester.tap(find.text('Install 2 package(s)'));
    await tester.pump();
    expect(gateway.started.single, [
      'content',
      'install',
      'modrinth:sodium',
      '--instance',
      'main',
      '--game',
      'eco:test',
      '--allow-download',
      '--yes',
    ]);
  });
}
