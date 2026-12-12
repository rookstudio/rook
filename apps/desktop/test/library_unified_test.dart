import 'dart:convert';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:rook_desktop/src/domain/library.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/library_page.dart';
import 'package:rook_desktop/src/ui/local_library_view.dart';
import 'package:rook_desktop/src/ui/localizations.dart';
import 'package:rook_desktop/src/ui/theme.dart';

LocalLibraryGame _local(String id, String name) =>
    LocalLibraryGame(id: id, name: name, ready: true);

LocalLibraryGame _module(
  String id,
  String name, {
  String source = 'module',
  String kind = 'module',
  String installState = '',
}) => LocalLibraryGame(
  id: id,
  gameId: id,
  name: name,
  source: source,
  kind: kind,
  ready: true,
  installState: installState,
);

Future<void> _pump(
  WidgetTester tester,
  Widget child, {
  Size size = const Size(1440, 1200),
}) async {
  tester.view.physicalSize = size;
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.resetPhysicalSize);
  addTearDown(tester.view.resetDevicePixelRatio);
  await tester.pumpWidget(
    PrismApp(
      theme: buildLauncherTheme(),
      localizationsDelegates: const [LauncherUiDelegate()],
      home: SingleChildScrollView(
        padding: const EdgeInsets.all(20),
        child: child,
      ),
    ),
  );
  await tester.pumpAndSettle();
}

void main() {
  test('legacy local rows infer their platform id and source', () {
    final entry = LocalLibraryGame.fromJson({
      'id': 'hades',
      'name': 'Hades',
      'ready': true,
    });

    expect(entry.isLocal, isTrue);
    expect(entry.source, 'local');
    expect(entry.kind, 'local');
    expect(entry.gameId, isEmpty);
    expect(entry.platformId, 'library:hades');
    expect(entry.sourceLabel, 'LOCAL');
    expect(entry.stateLabel, 'READY');
  });

  test('unified rows keep their declared source, kind and install state', () {
    final entry = LocalLibraryGame.fromJson({
      'id': 'steam:570',
      'gameId': 'steam:570',
      'name': 'Dota 2',
      'source': 'steam',
      'kind': 'store',
      'installState': 'not-installed',
      'installDetail': 'Steam owns the install',
      'launchCount': 4,
      'next': 'rl steam install 570',
      'steps': [
        {'label': 'Installed', 'done': false},
      ],
      'targets': [
        {'id': 'target', 'name': 'Target'},
      ],
    });

    expect(entry.isLocal, isFalse);
    expect(entry.source, 'steam');
    expect(entry.kind, 'store');
    expect(entry.platformId, 'steam:570');
    expect(entry.sourceLabel, 'STEAM');
    expect(entry.kindLabel, 'STORE');
    expect(entry.installStateLabel, 'NOT INSTALLED');
    expect(entry.stateLabel, 'NOT INSTALLED');
    expect(entry.installDetail, 'Steam owns the install');
    expect(entry.launchCount, 4);
    expect(entry.next, 'rl steam install 570');
  });

  test('a namespaced row without a declared source is a module entry', () {
    final entry = LocalLibraryGame.fromJson({
      'id': 'eco:alpha',
      'name': 'Alpha',
    });

    expect(entry.isLocal, isFalse);
    expect(entry.source, 'module');
    expect(entry.kind, 'module');
    expect(entry.platformId, 'eco:alpha');
  });

  test('stale rows decode from the flag or the fact and never read ready', () {
    final flagged = LocalLibraryGame.fromJson({
      'id': 'saved',
      'gameId': 'library:saved',
      'name': 'Saved',
      'source': 'local',
      'kind': 'local',
      'ready': true,
      'installState': 'installed',
      'stale': true,
    });
    final fromFact = LocalLibraryGame.fromJson({
      'id': 'eco:alpha',
      'gameId': 'eco:alpha',
      'name': 'Alpha',
      'source': 'module',
      'facts': {'stale': 'true'},
    });

    expect(flagged.stale, isTrue);
    expect(flagged.isLocal, isTrue);
    expect(flagged.hasLocalActions, isFalse);
    expect(flagged.stateLabel, 'STALE');
    expect(fromFact.stale, isTrue);
    expect(fromFact.hasLocalActions, isFalse);
    expect(fromFact.stateLabel, 'STALE');
  });

  test('an empty payload decodes without throwing', () {
    final entry = LocalLibraryGame.fromJson(const {});

    expect(entry.id, isEmpty);
    expect(entry.platformId, isEmpty);
    expect(entry.playtimeSeconds, 0);
    expect(entry.genres, isEmpty);
  });

  test('detail decoding accepts the nested entry payload', () {
    final detail = LocalLibraryDetail.fromJson({
      'entry': {
        'id': 'hades',
        'name': 'Hades',
        'ready': true,
        'playtimeSeconds': 1800,
      },
    });

    expect(detail.id, 'hades');
    expect(detail.name, 'Hades');
    expect(detail.ready, isTrue);
    expect(detail.playtimeSeconds, 1800);
  });

  test('the listing covers entries and keeps only unlisted module games', () {
    final library = LocalLibrary.fromJson({
      'games': [
        {'id': 'hades', 'name': 'Hades'},
        {
          'id': 'eco:alpha',
          'gameId': 'eco:alpha',
          'name': 'Alpha',
          'source': 'module',
        },
      ],
    });

    final remaining = uncoveredOverviewGames(library, [
      Game(id: 'library:hades', name: 'Hades'),
      Game(id: 'eco:alpha', name: 'Alpha'),
      Game(id: 'eco:beta', name: 'Beta'),
    ]);

    expect(remaining.map((game) => game.id).toList(), ['eco:beta']);
  });

  test('stale rows still cover their overview cards', () {
    final library = LocalLibrary.fromJson({
      'games': [
        {'id': 'saved', 'name': 'Saved', 'source': 'local', 'stale': true},
        {
          'id': 'eco:alpha',
          'gameId': 'eco:alpha',
          'name': 'Alpha',
          'source': 'module',
          'stale': true,
        },
      ],
    });

    final remaining = uncoveredOverviewGames(library, [
      Game(id: 'library:saved', name: 'Saved'),
      Game(id: 'eco:alpha', name: 'Alpha'),
      Game(id: 'eco:beta', name: 'Beta'),
    ]);

    expect(remaining.map((game) => game.id).toList(), ['eco:beta']);
  });

  test('a missing library module still shows every overview game', () {
    final remaining = uncoveredOverviewGames(null, [
      Game(id: 'library:hades', name: 'Hades'),
      Game(id: 'eco:alpha', name: 'Alpha'),
    ]);

    expect(remaining.map((game) => game.id).toList(), [
      'library:hades',
      'eco:alpha',
    ]);
  });

  testWidgets('the grid shows source and kind badges for every entry', (
    tester,
  ) async {
    final controller = LauncherController(FakeLauncherGateway(seeded: false));
    await _pump(
      tester,
      LocalLibraryBrowser(
        controller: controller,
        games: [
          _local('hades', 'Hades'),
          _module('eco:alpha', 'Alpha Game'),
          _module(
            'steam:42',
            'Space Quest',
            source: 'steam',
            kind: 'store',
            installState: 'installed',
          ),
        ],
        onOpen: (_) {},
        onOpenWorkspace: (_) {},
        onCommand: (_) {},
      ),
    );

    expect(find.text('LOCAL'), findsOneWidget);
    expect(find.text('MODULE'), findsOneWidget);
    expect(find.text('STEAM'), findsOneWidget);
    expect(find.text('STORE'), findsOneWidget);
    expect(find.text('INSTALLED'), findsOneWidget);
    expect(find.text('READY'), findsNWidgets(2));

    // The grid itself never exposes local detail actions.
    expect(find.text('Play'), findsNothing);
    expect(find.text('Edit recipe'), findsNothing);
  });

  testWidgets('a stale row shows STALE and skips local-only actions', (
    tester,
  ) async {
    final controller = LauncherController(FakeLauncherGateway(seeded: false));
    final opened = <String>[];
    final workspaces = <String>[];
    await _pump(
      tester,
      LocalLibraryBrowser(
        controller: controller,
        games: [
          LocalLibraryGame(
            id: 'saved',
            gameId: 'library:saved',
            name: 'Saved Game',
            source: 'local',
            kind: 'local',
            ready: true,
            stale: true,
          ),
        ],
        onOpen: (game) => opened.add(game.id),
        onOpenWorkspace: (game) => workspaces.add(game.platformId),
        onCommand: (_) {},
      ),
    );

    expect(find.text('STALE'), findsOneWidget);
    expect(find.text('READY'), findsNothing);

    await tester.tap(find.text('Saved Game'));
    await tester.pumpAndSettle();

    expect(opened, isEmpty);
    expect(workspaces, isEmpty);
  });

  testWidgets('local rows open their detail and module rows their workspace', (
    tester,
  ) async {
    final controller = LauncherController(FakeLauncherGateway(seeded: false));
    final opened = <String>[];
    final workspaces = <String>[];
    await _pump(
      tester,
      LocalLibraryBrowser(
        controller: controller,
        games: [_local('hades', 'Hades'), _module('eco:alpha', 'Alpha Game')],
        onOpen: (game) => opened.add(game.id),
        onOpenWorkspace: (game) => workspaces.add(game.platformId),
        onCommand: (_) {},
      ),
    );

    await tester.tap(find.text('Alpha Game'));
    await tester.pumpAndSettle();

    expect(opened, isEmpty);
    expect(workspaces, ['eco:alpha']);

    await tester.tap(find.text('Hades'));
    await tester.pumpAndSettle();

    expect(opened, ['hades']);
    expect(workspaces, ['eco:alpha']);
  });

  testWidgets('a module row without a workspace never opens the local detail', (
    tester,
  ) async {
    final controller = LauncherController(FakeLauncherGateway(seeded: false));
    final opened = <String>[];
    await _pump(
      tester,
      LocalLibraryBrowser(
        controller: controller,
        games: [_local('hades', 'Hades'), _module('eco:alpha', 'Alpha Game')],
        onOpen: (game) => opened.add(game.id),
        onCommand: (_) {},
      ),
    );

    await tester.tap(find.text('Alpha Game'));
    await tester.pumpAndSettle();

    expect(opened, isEmpty);
  });

  testWidgets('the page renders one grid and deduplicates module cards', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(1440, 1200);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);

    final gateway = _UnifiedLibraryGateway();
    final controller = LauncherController(gateway)
      ..overview = Overview(
        games: [
          Game(
            id: 'library:hades',
            name: 'Hades',
            ready: true,
            capabilities: GameCapabilities(contributesInstances: true),
          ),
          Game(
            id: 'eco:alpha',
            name: 'Alpha',
            ready: true,
            capabilities: GameCapabilities(contributesInstances: true),
          ),
          Game(
            id: 'eco:beta',
            name: 'Beta',
            ready: false,
            capabilities: GameCapabilities(contributesInstances: true),
          ),
        ],
      );
    final opened = <String>[];
    await tester.pumpWidget(
      PrismApp(
        theme: buildLauncherTheme(),
        localizationsDelegates: const [LauncherUiDelegate()],
        home: ListenableBuilder(
          listenable: controller,
          builder: (context, _) => LibraryPage(
            controller: controller,
            onOpenGame: (game) => opened.add(game.id),
            onOpenDiscover: () {},
          ),
        ),
      ),
    );
    await tester.pump(const Duration(milliseconds: 600));

    // Both listed overview games are covered by the catalog, so they are not
    // rendered a second time; only the unlisted module keeps its card.
    expect(find.text('Hades'), findsOneWidget);
    expect(find.text('Alpha'), findsOneWidget);
    expect(find.text('Beta'), findsOneWidget);
    expect(find.text('Module cards'), findsNothing);
    expect(find.text('Other modules'), findsOneWidget);

    await tester.tap(find.text('Alpha'));
    await tester.pumpAndSettle();

    expect(opened, ['eco:alpha']);
    expect(find.text('Edit recipe'), findsNothing);

    await tester.tap(find.text('Hades'));
    await tester.pumpAndSettle();

    expect(find.text('Edit recipe'), findsOneWidget);

    await tester.tap(find.text('Library').last);
    await tester.pumpAndSettle();

    // A failed refresh keeps the last-known catalog visible and dismissible instead of
    // replacing the whole page with an error banner.
    controller.localLibraryError = 'refresh failed';
    controller.notifyListeners();
    await tester.pumpAndSettle();

    expect(find.text('refresh failed'), findsOneWidget);
    expect(find.text('Hades'), findsOneWidget);

    await tester.tap(find.byTooltip('Dismiss'));
    await tester.pumpAndSettle();
    expect(find.text('refresh failed'), findsNothing);
  });
}

class _UnifiedLibraryGateway extends FakeLauncherGateway {
  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    if (argv.length >= 2 && argv[0] == 'library' && argv[1] == 'list') {
      return CommandResult(
        succeeded: true,
        fields: [CommandField(label: 'Games', value: '2')],
        payloadType: 'LibraryEntryList',
        schemaVersion: 2,
        payloadJson: jsonEncode({
          'games': [
            {
              'id': 'hades',
              'gameId': 'library:hades',
              'name': 'Hades',
              'source': 'local',
              'kind': 'local',
              'ready': true,
            },
            {
              'id': 'eco:alpha',
              'gameId': 'eco:alpha',
              'name': 'Alpha',
              'source': 'module',
              'kind': 'module',
              'ready': true,
              'installState': 'installed',
            },
          ],
          'total': 2,
        }),
      );
    }
    return super.runCommand(argv);
  }
}
