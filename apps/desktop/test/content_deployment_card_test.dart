import 'dart:convert';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/content_deployment_card.dart';
import 'package:rook_desktop/src/ui/localizations.dart';
import 'package:rook_desktop/src/ui/theme.dart';

const _blockedPlan = {
  'instanceId': 'main',
  'operationId': 'op-1',
  'planHash': 'aaaa1111bbbb2222',
  'method': 'copy',
  'canApply': false,
  'operations': [
    {
      'kind': 'write',
      'target': {'rootId': 'instance', 'relativePath': 'mods/a.jar'},
      'entryId': 'a',
      'reason': 'desired-missing',
    },
  ],
  'conflicts': [
    {
      'target': {'rootId': 'instance', 'relativePath': 'mods/a.jar'},
      'entryIds': ['a', 'b'],
      'kind': 'content.deployment.duplicate-target',
      'message': 'Two entries claim the path.',
      'winnerEntryId': 'a',
    },
  ],
  'warnings': ['A backup will be kept.'],
};

const _readyPlan = {
  'instanceId': 'main',
  'operationId': 'op-2',
  'planHash': 'cccc3333dddd4444',
  'method': 'copy',
  'canApply': true,
  'operations': [
    {
      'kind': 'write',
      'target': {'rootId': 'instance', 'relativePath': 'mods/a.jar'},
      'entryId': 'a',
      'reason': 'desired-missing',
    },
  ],
  'conflicts': [],
  'warnings': [],
};

const _verify = {
  'instanceId': 'main',
  'ok': false,
  'revision': 'r1',
  'tracked': 1,
  'deployed': 0,
  'modified': 1,
  'missing': 0,
  'unverified': 0,
  'findings': [
    {
      'target': {'rootId': 'instance', 'relativePath': 'mods/a.jar'},
      'entryId': 'a',
      'state': 'modified',
      'detail': 'bytes differ',
    },
  ],
  'conflicts': [],
  'warnings': [],
};

class _DeploymentGateway extends FakeLauncherGateway {
  _DeploymentGateway({required this.plan});

  final Map<String, Object?> plan;

  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    if (argv.length >= 2 && argv[0] == 'content') {
      final json = switch (argv[1]) {
        'status' => {
          'instanceId': 'main',
          'revision': 'r1',
          'method': 'copy',
          'files': [
            {
              'target': {'rootId': 'instance', 'relativePath': 'mods/a.jar'},
              'entryId': 'a',
              'state': 'modified',
            },
          ],
          'conflicts': [],
          'warnings': [],
        },
        'diff' => plan,
        'verify' => _verify,
        'ingest' => {
          'applied': true,
          'operationId': 'ingest-1',
          'revision': 'r2',
          'adopted': 1,
          'missing': 0,
          'warnings': [],
        },
        _ => null,
      };
      if (json != null) {
        return CommandResult(
          succeeded: true,
          payloadType: switch (argv[1]) {
            'status' => 'ContentDeploymentState',
            'diff' => 'ContentDeploymentPlan',
            'verify' => 'LauncherContentDeploymentVerification',
            'ingest' => 'ContentDeploymentIngestResult',
            _ => '',
          },
          schemaVersion: 2,
          payloadJson: jsonEncode(json),
        );
      }
    }
    return super.runCommand(argv);
  }
}

Future<void> _pump(WidgetTester tester, _DeploymentGateway gateway) async {
  tester.view.physicalSize = const Size(1200, 1200);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.resetPhysicalSize);
  addTearDown(tester.view.resetDevicePixelRatio);
  final controller = LauncherController(gateway);
  await tester.pumpWidget(
    PrismApp(
      theme: buildLauncherTheme(),
      localizationsDelegates: const [LauncherUiDelegate()],
      builder: (context, child) {
        final size = MediaQuery.sizeOf(context);
        return ViewScope(
          size: size,
          isMobile: false,
          child: child ?? const SizedBox.shrink(),
        );
      },
      home: SingleChildScrollView(
        child: ContentDeploymentCard(
          controller: controller,
          gameId: 'eco:test',
          instanceId: 'main',
        ),
      ),
    ),
  );
  await tester.pump(const Duration(milliseconds: 100));
}

void main() {
  testWidgets('a blocked plan shows its conflict and cannot apply', (tester) async {
    final gateway = _DeploymentGateway(plan: _blockedPlan);
    await _pump(tester, gateway);

    await tester.tap(find.text('Review plan'));
    await tester.pumpAndSettle();

    expect(find.text('BLOCKED'), findsOneWidget);
    expect(find.text('File conflicts (1)'), findsOneWidget);
    expect(
      find.textContaining('Two entries claim the path.'),
      findsOneWidget,
    );
    expect(
      find.textContaining('content.deployment.duplicate-target'),
      findsOneWidget,
    );
    expect(find.textContaining('entries a, b'), findsOneWidget);
    expect(find.textContaining('winner a'), findsOneWidget);
    expect(find.textContaining('desired-missing'), findsOneWidget);
    final apply = tester.widget<FilledButton>(
      find.widgetWithText(FilledButton, 'Apply reviewed plan'),
    );
    expect(apply.onPressed, isNull);
  });

  testWidgets('the exact reviewed plan hash is sent to deploy', (tester) async {
    final gateway = _DeploymentGateway(plan: _readyPlan);
    await _pump(tester, gateway);

    await tester.tap(find.text('Review plan'));
    await tester.pumpAndSettle();
    expect(find.text('CAN APPLY'), findsOneWidget);

    await tester.tap(find.text('Apply reviewed plan'));
    await tester.pump(const Duration(milliseconds: 200));
    await tester.pumpAndSettle();

    expect(gateway.startedCommands, isNotEmpty);
    expect(gateway.startedCommands.first, [
      'content',
      'deploy',
      '--game',
      'eco:test',
      '--instance',
      'main',
      '--method',
      'copy',
      '--plan-hash',
      'cccc3333dddd4444',
      '--yes',
    ]);
  });

  testWidgets('adopting external changes sends both selectors and confirms', (tester) async {
    final gateway = _DeploymentGateway(plan: _readyPlan);
    await _pump(tester, gateway);

    await tester.tap(find.text('Check files'));
    await tester.pumpAndSettle();
    final adopt = tester.widget<TextButton>(
      find.widgetWithText(TextButton, 'Adopt changes…'),
    );
    expect(adopt.onPressed, isNotNull);
    await tester.ensureVisible(find.text('Adopt changes…'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Adopt changes…'));
    await tester.pumpAndSettle();
    expect(find.text('Adopt external changes?'), findsOneWidget);
    expect(find.textContaining('1 modified and 0 untracked'), findsOneWidget);
    await tester.tap(find.widgetWithText(FilledButton, 'Adopt'));
    await tester.pump(const Duration(milliseconds: 200));
    await tester.pumpAndSettle();

    expect(gateway.startedCommands, isNotEmpty);
    expect(gateway.startedCommands.first, [
      'content',
      'ingest',
      '--game',
      'eco:test',
      '--instance',
      'main',
      '--all-modified',
      '--yes',
    ]);
  });

  testWidgets('verify renders drift without inventing a percentage', (tester) async {
    final gateway = _DeploymentGateway(plan: _readyPlan);
    await _pump(tester, gateway);

    await tester.tap(find.text('Verify'));
    await tester.pumpAndSettle();

    expect(find.text('DRIFT'), findsOneWidget);
    expect(find.textContaining('1 modified'), findsOneWidget);
    expect(find.textContaining('bytes differ'), findsOneWidget);
    expect(find.textContaining('%'), findsNothing);
  });
}
