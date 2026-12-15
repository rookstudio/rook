import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/app.dart';
import 'package:rook_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:rook_desktop/src/domain/library.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/command_panel.dart';
import 'package:rook_desktop/src/ui/local_library_view.dart';
import 'package:rook_desktop/src/ui/localizations.dart';
import 'package:rook_desktop/src/ui/prompt_banner.dart';
import 'package:rook_desktop/src/ui/theme.dart';
import 'package:rook_desktop/src/version.dart';

import 'support/demo_launcher_gateway.dart';

Future<void> _pumpApp(WidgetTester tester, FakeLauncherGateway gateway) async {
  tester.view.physicalSize = const Size(1440, 1000);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.resetPhysicalSize);
  addTearDown(tester.view.resetDevicePixelRatio);
  await tester.pumpWidget(RookApp(gateway: gateway));
  await tester.pump(const Duration(milliseconds: 500));
}

Future<void> _openGame(WidgetTester tester, String game) async {
  await tester.tap(find.text('Open game'));
  await tester.pumpAndSettle();
  expect(find.text('Back'), findsOneWidget);
  expect(find.text('Commands'), findsOneWidget);
  expect(find.text('Minecraft'), findsWidgets);
  expect(game, isNotEmpty);
}

Future<void> _openCommandForm(WidgetTester tester, String label) async {
  final card = find.ancestor(of: find.text(label), matching: find.byType(Card));
  final run = find.descendant(of: card, matching: find.text('Run'));
  await tester.ensureVisible(run.first);
  await tester.pumpAndSettle();
  await tester.tap(run.first);
  await tester.pumpAndSettle();
}

Future<void> _runCommand(WidgetTester tester, String label) async {
  await _openCommandForm(tester, label);
  final run = find.text('Run').last;
  await tester.ensureVisible(run);
  await tester.pumpAndSettle();
  await tester.tap(run);
  await tester.pumpAndSettle();
}

void main() {
  testWidgets('command result reports a Steam handoff without an exit claim', (
    tester,
  ) async {
    final result = CommandResult(
      succeeded: true,
      fields: [
        CommandField(
          label: 'Launch outcome',
          value: 'handed to Steam; Steam owns the game process and its exit',
        ),
      ],
      payloadJson: '{"launchOutcome":"external-handoff"}',
    );

    await tester.pumpWidget(
      PrismApp(
        theme: buildLauncherTheme(),
        home: SingleChildScrollView(child: CommandResultCard(result: result)),
      ),
    );
    await tester.pumpAndSettle();

    expect(find.text('Launch outcome'), findsOneWidget);
    expect(find.textContaining('handed to Steam'), findsOneWidget);
    expect(find.text('OK'), findsOneWidget);
    expect(find.textContaining('exited successfully'), findsNothing);
  });

  testWidgets(
    'a neutral server list renders typed rows without the raw payload',
    (tester) async {
      final result = CommandResult(
        succeeded: true,
        payloadType: 'LauncherServerBrowserList',
        schemaVersion: 2,
        payloadJson: '{"servers":[{"id":"ss14://carp.test","name":"Carp","address":"ss14://carp.test","gameId":"eco:ss14","players":12,"maxPlayers":80,"favorite":true,"status":"hub"}]}',
      );

      await tester.pumpWidget(
        PrismApp(
          theme: buildLauncherTheme(),
          home: SingleChildScrollView(child: CommandResultCard(result: result)),
        ),
      );
      await tester.pumpAndSettle();

      expect(find.text('Carp'), findsOneWidget);
      expect(find.text('ss14://carp.test'), findsOneWidget);
      expect(find.text('12/80'), findsOneWidget);
      expect(find.text('MACHINE PAYLOAD'), findsNothing);
    },
  );

  testWidgets('a failed result renders its diagnostic and runs the next argv', (
    tester,
  ) async {
    List<String>? ran;
    final result = CommandResult(
      succeeded: false,
      error: 'The instance is missing.',
      diagnostics: [
        Diagnostic(
          code: 'INSTANCE_MISSING',
          severity: 'error',
          message: 'The instance is missing.',
          hint: 'Create it first.',
          next: const ['minecraft', 'instance', 'create'],
        ),
      ],
    );

    await tester.pumpWidget(
      PrismApp(
        theme: buildLauncherTheme(),
        home: SingleChildScrollView(
          child: CommandResultCard(
            result: result,
            onRunNext: (argv) async => ran = argv,
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();

    expect(find.text('INSTANCE_MISSING'), findsOneWidget);
    expect(find.textContaining('Create it first.'), findsOneWidget);
    expect(find.text('rl minecraft instance create'), findsOneWidget);

    await tester.tap(find.text('Run next'));
    await tester.pumpAndSettle();
    expect(ran, ['minecraft', 'instance', 'create']);
  });

  testWidgets('home renders module cards and opens a game workspace', (
    tester,
  ) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);

    expect(find.text('Rook'), findsOneWidget);
    expect(find.text('Survival'), findsWidgets);
    expect(find.text('Steve'), findsWidgets);
    expect(find.text('FAKE BACKEND'), findsOneWidget);
    expect(find.text('Your games'), findsOneWidget);
    expect(find.text('Sunrise'), findsWidgets);

    await _openGame(tester, 'Minecraft');
    expect(find.text('minecraft instance create'), findsOneWidget);
    expect(find.text('minecraft instance list'), findsOneWidget);
    expect(find.text('sunrise status'), findsNothing);
    expect(find.text('Instances'), findsOneWidget);
    expect(find.text('Steve'), findsWidgets);
    expect(find.text('No bound account'), findsNothing);
  });

  testWidgets('game workspace generates a form and runs a command', (
    tester,
  ) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);
    await _openGame(tester, 'Minecraft');

    await _runCommand(tester, 'minecraft java list');
    expect(find.text('minecraft java list'), findsWidgets);
    expect(find.text('Run with live log'), findsOneWidget);

    await tester.tap(find.text('Run').last);
    await tester.pumpAndSettle();
    expect(find.text('Command result'), findsWidgets);
    expect(find.textContaining('Automatic'), findsWidgets);
  });

  testWidgets('prompt banner submits the selected option', (tester) async {
    final gateway = FakeLauncherGateway();
    final controller = LauncherController(gateway);
    await controller.startCommand(['prompt', 'select']);
    await tester.pump();

    await tester.pumpWidget(
      PrismApp(
        theme: buildLauncherTheme(),
        home: SingleChildScrollView(
          child: PromptBanner(
            controller: controller,
            prompt: controller.pendingPrompt!,
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();

    expect(find.text('Waiting for input'), findsOneWidget);
    expect(find.text('Pick an option'), findsOneWidget);
    expect(find.textContaining('second'), findsOneWidget);

    await tester.tap(find.textContaining('second'));
    await tester.pumpAndSettle();

    expect(gateway.promptAnswers, hasLength(1));
    expect(gateway.promptAnswers.single['selectedIndex'], 1);
    expect(controller.pendingPrompt, isNull);
    controller.dispose();
  });

  testWidgets('secret prompt obscures its answer and sends text', (
    tester,
  ) async {
    final gateway = FakeLauncherGateway();
    final controller = LauncherController(gateway);
    await controller.startCommand(['prompt', 'secret']);
    await tester.pump();

    await tester.pumpWidget(
      PrismApp(
        theme: buildLauncherTheme(),
        home: SingleChildScrollView(
          child: PromptBanner(
            controller: controller,
            prompt: controller.pendingPrompt!,
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();

    final field = tester.widget<TextField>(find.byType(TextField));
    expect(field.obscureText, isTrue);
    expect(field.autocorrect, isFalse);
    expect(field.enableSuggestions, isFalse);
    expect(field.decoration?.hintText, 'Enter secret value');

    await tester.enterText(find.byType(TextField), 'hunter2');
    await tester.tap(find.text('Submit'));
    await tester.pumpAndSettle();

    expect(gateway.promptAnswers.single['text'], 'hunter2');
    controller.dispose();
  });

  testWidgets('workspace renders a selected subject and neutral facts', (
    tester,
  ) async {
    final gateway = FakeLauncherGateway(
      overview: Overview(
        games: [
          Game(
            id: 'eco:relay',
            name: 'Relay Ops',
            ready: true,
            summary: 'Ready',
            selectedSubject: GameSubject(
              kind: 'server',
              id: 'eu-1',
              displayName: 'EU One',
            ),
            facts: const {
              'engine': 'Relay 1.0',
              'blank': '   ',
              'future_token': 'accepted',
            },
          ),
        ],
      ),
    );
    await _pumpApp(tester, gateway);
    await tester.tap(find.text('Open game'));
    await tester.pumpAndSettle();

    expect(find.text('Selected server'), findsOneWidget);
    expect(find.text('EU One'), findsOneWidget);
    expect(find.text('Engine: Relay 1.0'), findsOneWidget);
    expect(find.text('Future Token: accepted'), findsOneWidget);
    expect(find.textContaining('Blank:'), findsNothing);
  });

  testWidgets('a game that does not use accounts does not prompt for one', (
    tester,
  ) async {
    final gateway = FakeLauncherGateway(
      overview: Overview(
        games: [
          Game(
            id: 'eco:terraria',
            name: 'Terraria',
            ready: true,
            summary: 'Ready through Steam',
            next: 'terraria play',
            capabilities: GameCapabilities(
              hasMods: true,
              canLaunch: true,
              externalStores: ['steam'],
            ),
            installState: 'installed',
          ),
        ],
      ),
    );
    await _pumpApp(tester, gateway);

    expect(find.text('Create a player first'), findsNothing);
    expect(find.text('Open accounts'), findsNothing);
    expect(find.text('No bound account'), findsNothing);
    expect(find.text('Terraria'), findsWidgets);
  });

  testWidgets('each module gets its own workspace and commands', (
    tester,
  ) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);

    await tester.tap(find.text('Sunrise').first);
    await tester.pumpAndSettle();
    expect(find.text('Back'), findsOneWidget);
    expect(find.text('Commands'), findsOneWidget);
    expect(find.text('sunrise setup'), findsOneWidget);
    expect(find.text('sunrise status'), findsOneWidget);
    expect(find.text('minecraft java list'), findsNothing);
  });

  testWidgets('a third module gets a workspace without Dart changes', (
    tester,
  ) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);

    await tester.tap(find.text('Terraria').first);
    await tester.pumpAndSettle();
    expect(find.text('Back'), findsOneWidget);
    expect(find.text('terraria world list'), findsOneWidget);
    expect(find.text('minecraft java list'), findsNothing);
    expect(find.text('Instances'), findsNothing);
    expect(find.text('No bound account'), findsNothing);
    expect(find.text('World'), findsNothing);
    expect(find.text('STEAM · installed · build 26902183'), findsOneWidget);
  });

  testWidgets('generated form warns about a selected process effect', (
    tester,
  ) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);

    await tester.tap(find.text('Sunrise').first);
    await tester.pumpAndSettle();
    await _openCommandForm(tester, 'sunrise play');

    expect(find.text('EFFECT: PROCESS'), findsOneWidget);
    expect(find.text('Run with live log'), findsWidgets);
    await tester.tap(find.byType(Switch).first);
    await tester.pump();
    expect(
      find.text('This action will start an external process.'),
      findsOneWidget,
    );
    expect(
      find.text('I authorize these effects for this run.'),
      findsOneWidget,
    );
    await tester.tap(find.text('Close'));
    await tester.pumpAndSettle();
  });

  testWidgets('generated form submits a consented command as a stream', (
    tester,
  ) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);

    await tester.tap(find.text('Sunrise').first);
    await tester.pumpAndSettle();
    await _openCommandForm(tester, 'sunrise play');
    await tester.tap(find.byType(Switch).first);
    await tester.pump();
    await tester.tap(find.byType(Switch).last);
    await tester.pump();
    await tester.tap(find.text('Run with live log').last);
    await tester.pumpAndSettle();

    expect(gateway.startedCommands.single, [
      'sunrise',
      'play',
      '--allow-launch',
    ]);
  });

  testWidgets('preflight is required before a network consent submit', (
    tester,
  ) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);
    await _openGame(tester, 'Minecraft');
    await _openCommandForm(tester, 'minecraft instance install');

    await tester.enterText(find.byType(TextField).first, 'demo');
    await tester.enterText(find.byType(TextField).at(1), 'all');
    await tester.pumpAndSettle();

    expect(find.text('Preview plan'), findsOneWidget);
    var run = tester.widget<FilledButton>(
      find.widgetWithText(FilledButton, 'Run in background'),
    );
    expect(run.onPressed, isNull);

    await tester.tap(find.text('Preview plan'));
    await tester.pumpAndSettle();

    expect(find.text('Plan preview'), findsOneWidget);
    await tester.tap(find.byType(Switch).last);
    await tester.pumpAndSettle();
    run = tester.widget<FilledButton>(
      find.widgetWithText(FilledButton, 'Run in background'),
    );
    expect(run.onPressed, isNotNull);
  });

  testWidgets('accounts page lists accounts and creates an offline player', (
    tester,
  ) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);

    await tester.tap(find.text('Accounts'));
    await tester.pumpAndSettle();

    expect(find.text('Saved accounts'), findsOneWidget);
    expect(find.text('Steve'), findsWidgets);
    expect(find.text('Create an offline player'), findsOneWidget);

    await tester.enterText(find.byType(TextField).first, 'Alex');
    await tester.tap(find.text('Create'));
    await tester.pumpAndSettle();

    expect(find.text('Alex'), findsWidgets);
  });

  testWidgets('settings reports the desktop version and daemon status', (
    tester,
  ) async {
    final gateway = FakeLauncherGateway();
    await _pumpApp(tester, gateway);

    await tester.tap(find.text('Settings'));
    await tester.pumpAndSettle();

    expect(find.text(appVersion), findsOneWidget);
    expect(find.textContaining('Fake in-process backend'), findsOneWidget);
    expect(find.text('modules.trust-mode'), findsOneWidget);
    expect(find.text('updates.channel'), findsOneWidget);
    expect(find.text('required'), findsWidgets);
  });

  testWidgets('tools page runs doctor and the command runner', (tester) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);

    await tester.tap(find.text('Tools'));
    await tester.pumpAndSettle();

    expect(find.text('Health'), findsOneWidget);
    expect(find.text('Command runner'), findsOneWidget);
    expect(find.textContaining('product-state'), findsWidgets);

    await tester.enterText(find.byType(TextField).first, 'commands');
    await tester.tap(find.text('Run'));
    await tester.pumpAndSettle();

    expect(find.text('Command result'), findsWidgets);
    expect(find.textContaining('minecraft instance create'), findsWidgets);
  });

  testWidgets(
    'raw runner routes a destructive command through its consent form',
    (tester) async {
      final gateway = FakeLauncherGateway();
      await _pumpApp(tester, gateway);
      await tester.tap(find.text('Tools'));
      await tester.pumpAndSettle();

      await tester.enterText(
        find.byType(TextField).first,
        'module remove sample --yes',
      );
      await tester.tap(find.text('Run'));
      await tester.pumpAndSettle();

      expect(find.textContaining('module remove'), findsWidgets);
      expect(gateway.startedCommands, isEmpty);
      expect(
        gateway.runCommands.where(
          (argv) => argv.join(' ') == 'module remove sample --yes',
        ),
        isEmpty,
      );
    },
  );

  testWidgets('unhealthy doctor renders findings without a refused banner', (
    tester,
  ) async {
    final gateway = FakeLauncherGateway(doctorHealthy: false);
    await _pumpApp(tester, gateway);

    await tester.tap(find.text('Tools'));
    await tester.pumpAndSettle();

    expect(find.text('CHECK'), findsOneWidget);
    expect(find.textContaining('product-state-warning'), findsWidgets);
    expect(find.text('the launcher core refused the command'), findsNothing);
  });

  testWidgets('tools page lists a retained operation and attaches', (
    tester,
  ) async {
    final gateway = FakeLauncherGateway(
      commandStep: const Duration(milliseconds: 5),
    );
    // The fake timer fires while the app pump advances the test clock, so the
    // retained operation is finished by the time the Tools page loads.
    await gateway.startCommand(['terraria', 'world', 'list']);
    await _pumpApp(tester, gateway);

    await tester.tap(find.text('Tools'));
    await tester.pumpAndSettle();

    expect(find.text('Core daemon operations'), findsOneWidget);
    expect(find.text('Transport operations'), findsOneWidget);
    expect(find.text('rl terraria world list'), findsOneWidget);
    expect(find.text('Attach'), findsOneWidget);

    await tester.tap(find.text('Attach'));
    await tester.pumpAndSettle();

    expect(find.text('rl terraria world list'), findsWidgets);
    expect(find.textContaining('succeeded'), findsWidgets);
  });

  testWidgets('modules page lists modules and trust labels', (tester) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);

    await tester.tap(
      find.descendant(
        of: find.byType(NavigationSidebar),
        matching: find.text('Modules'),
      ),
    );
    await tester.pumpAndSettle();

    expect(find.text('re:core'), findsOneWidget);
    expect(find.text('eco:alpha'), findsOneWidget);
    expect(find.text('eco:beta'), findsOneWidget);
    expect(find.text('SIGNED'), findsWidgets);
    expect(find.text('UNSIGNED'), findsOneWidget);
    expect(find.text('TRUST PERMISSIVE'), findsOneWidget);
    expect(find.textContaining('/var/lib/rook/modules'), findsWidgets);
    expect(find.text('GAME:ALPHA'), findsWidgets);
    expect(find.textContaining('trusted code'), findsWidgets);
    expect(find.text('Install package'), findsOneWidget);
    expect(find.text('Update'), findsOneWidget);
    expect(find.text('Rollback'), findsOneWidget);
    expect(find.text('Verify'), findsOneWidget);
    expect(find.text('Remove'), findsOneWidget);

    await tester.tap(find.text('Audit trust'));
    await tester.pumpAndSettle();

    expect(find.text('AUDIT HEALTHY'), findsOneWidget);
    expect(find.text('DIGEST-ONLY'), findsWidgets);
    expect(find.text('SIGNED'), findsWidgets);
    expect(find.text('UNSIGNED'), findsWidgets);
  });

  testWidgets('library renders local recipes and opens a detail page', (
    tester,
  ) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);

    await tester.tap(
      find.descendant(
        of: find.byType(NavigationSidebar),
        matching: find.text('Library'),
      ),
    );
    await tester.pumpAndSettle();

    expect(find.text('Catalog'), findsOneWidget);
    expect(find.text('Hades'), findsWidgets);
    expect(find.text('Skyrim'), findsWidgets);
    expect(find.text('Retro ROM'), findsWidgets);

    await tester.tap(find.text('List'));
    await tester.pumpAndSettle();
    expect(find.text('Hades'), findsWidgets);
    await tester.tap(find.text('Grid'));
    await tester.pumpAndSettle();

    await tester.enterText(find.byType(TextField).first, 'skyrim');
    await tester.pumpAndSettle();
    expect(find.text('Skyrim'), findsWidgets);
    expect(find.text('Hades'), findsNothing);

    await tester.enterText(find.byType(TextField).first, '');
    await tester.pumpAndSettle();
    await tester.tap(find.text('Hades').first);
    await tester.pumpAndSettle();

    expect(find.text('Playtime'), findsWidgets);
    expect(find.textContaining('2h 2m'), findsWidgets);
    expect(find.text('Profiles'), findsOneWidget);
    expect(find.text('Default'), findsWidgets);
    expect(find.text('Command workspace'), findsNothing);

    await tester.tap(find.text('Play'));
    await tester.pumpAndSettle();
    expect(
      gateway.startedCommands.any(
        (argv) => argv.take(2).join(' ') == 'library play',
      ),
      isTrue,
    );
  });

  testWidgets('local library pages a large collection', (tester) async {
    tester.view.physicalSize = const Size(1440, 1000);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);

    final controller = LauncherController(FakeLauncherGateway());
    final games = [
      for (var index = 0; index < 70; index++)
        LocalLibraryGame(
          id: 'bulk-$index',
          name: 'Game ${index.toString().padLeft(2, '0')}',
          ready: true,
          summary: 'Ready; starts the executable directly.',
        ),
    ];

    await tester.pumpWidget(
      PrismApp(
        theme: buildLauncherTheme(),
        localizationsDelegates: const [LauncherUiDelegate()],
        home: SingleChildScrollView(
          padding: const EdgeInsets.all(20),
          child: LocalLibraryBrowser(
            controller: controller,
            games: games,
            onOpen: (_) {},
            onCommand: (_) {},
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();

    expect(find.text('Game 00'), findsOneWidget);
    expect(find.text('Game 59'), findsOneWidget);
    expect(find.text('Game 60'), findsNothing);
    expect(find.text('Show 10 more'), findsOneWidget);

    await tester.ensureVisible(find.text('Show 10 more'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Show 10 more'));
    await tester.pumpAndSettle();

    expect(find.text('Game 69'), findsOneWidget);
    expect(find.text('Show 10 more'), findsNothing);
  });

  testWidgets('empty backend shows the neutral no-modules state', (
    tester,
  ) async {
    final gateway = FakeLauncherGateway();
    await _pumpApp(tester, gateway);

    expect(find.text('No game is installed'), findsOneWidget);
    expect(find.text('Discover games'), findsWidgets);
    expect(find.text('Create a player first'), findsNothing);

    await tester.tap(find.text('Accounts'));
    await tester.pumpAndSettle();
    expect(find.text('Saved accounts'), findsOneWidget);
    expect(find.text('Create an offline player'), findsOneWidget);
  });

  testWidgets('a module that uses accounts without one asks for an account', (
    tester,
  ) async {
    final gateway = FakeLauncherGateway(
      overview: Overview(
        games: [
          Game(
            id: 'sample:game',
            name: 'Sample Game',
            ready: false,
            capabilities: GameCapabilities(usesAccounts: true),
          ),
        ],
      ),
    );
    await _pumpApp(tester, gateway);

    expect(find.text('Create a player first'), findsOneWidget);
    expect(find.text('Open accounts'), findsOneWidget);

    await tester.tap(find.text('Open accounts'));
    await tester.pumpAndSettle();
    expect(find.text('Saved accounts'), findsOneWidget);
    expect(find.text('Create an offline player'), findsOneWidget);
  });
  testWidgets('discover page lists registry offers and optional modules', (
    tester,
  ) async {
    final gateway = DemoLauncherGateway();
    await _pumpApp(tester, gateway);

    await tester.tap(find.text('Discover'));
    await tester.pumpAndSettle();

    expect(find.text('Discover'), findsWidgets);
    expect(find.text('Alpha'), findsOneWidget);
    expect(find.text('Beta provider'), findsOneWidget);
    expect(find.text('OPTIONAL'), findsOneWidget);
    expect(find.text('INSTALLED'), findsOneWidget);
    expect(find.text('Fake game source'), findsOneWidget);
    expect(find.text('FRESH'), findsOneWidget);
  });
}
