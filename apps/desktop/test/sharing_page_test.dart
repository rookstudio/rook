import 'dart:convert';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/sharing_page.dart';
import 'package:rook_desktop/src/ui/theme.dart';

const _profileListPayload = {
  'profiles': [
    {
      'profileId': 'profile-1',
      'name': '',
      'profileName': 'Coop',
      'gameId': 'game:test',
      'gameName': 'Test Game',
      'revision': 2,
      'revisionId': 'rev-2',
      'role': 'owned',
      'policy': 'manual',
      'localTarget': 'target-1',
      'feed': null,
      'sourceKind': 'code',
      'attachments': 1,
      'approximateBytes': 2048,
      'description': null,
      'author': null,
      'createdAt': '',
      'updatedAt': '',
      'lastCheckedAt': null,
      'lastError': null,
      'publishedPath': null,
      'publishedRevisionId': null,
      'autoApply': false,
      'history': <Object?>[],
    },
  ],
};

const _targetListPayload = {
  'targets': [
    {
      'gameId': 'game:test',
      'gameName': 'Test Game',
      'id': 'target-1',
      'name': 'Default',
      'version': '1.2',
      'detail': 'Ready',
      'contentCount': 3,
      'kind': 'instance',
      'isolation': 'none',
      'canSelect': true,
      'allowsAutoApply': false,
    },
  ],
  'errors': <String>[],
};

const _syncPayload = {
  'items': [
    {
      'profileId': 'profile-1',
      'name': 'Coop',
      'status': 'current',
      'revision': 2,
      'detail': null,
    },
  ],
  'succeeded': true,
};

const _previewPayload = {
  'name': 'Feed Profile',
  'profileName': 'Feed Profile',
  'gameId': 'game:test',
  'gameName': 'Test Game',
  'revision': 3,
  'revisionId': 'rev-3',
  'codeLength': 0,
  'sourceKind': 'feed',
  'feed': 'https://feeds.example/coop.rlshare',
  'canApply': true,
  'summary': 'Ready to apply.',
  'steps': ['Download files'],
  'sources': [
    {'kind': 'https', 'prefix': 'https://cdn.example/', 'purpose': 'Content'},
  ],
  'downloadBytes': 4096,
  'conflicts': <String>[],
  'warnings': <String>[],
  'planId': 'plan-1',
  'files': [
    {
      'id': 'mod-a',
      'change': 'add',
      'name': 'Mod A',
      'version': '1.0',
      'size': 1024,
      'required': true,
      'trusted': true,
      'reason': null,
    },
  ],
};

class _SharingGateway extends FakeLauncherGateway {
  _SharingGateway({
    this.failFeedCheck = false,
    this.emptyProfiles = false,
    this.listSchemaVersion = 2,
  }) : super(commandStep: const Duration(milliseconds: 10));

  bool failFeedCheck;
  final bool emptyProfiles;
  final int listSchemaVersion;

  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    if (argv.length >= 2 && argv[0] == 'share') {
      if (argv[1] == 'list') {
        return CommandResult(
          succeeded: true,
          payloadType: 'LauncherShareProfileList',
          schemaVersion: listSchemaVersion,
          payloadJson: jsonEncode(
            emptyProfiles
                ? const {'profiles': <Object?>[]}
                : _profileListPayload,
          ),
        );
      }
      if (argv[1] == 'targets') {
        return CommandResult(
          succeeded: true,
          payloadType: 'LauncherShareTargetList',
          schemaVersion: 2,
          payloadJson: jsonEncode(_targetListPayload),
        );
      }
      if (argv[1] == 'sync') {
        if (failFeedCheck) {
          return CommandResult(
            succeeded: false,
            error: 'Feed unreachable',
            exitCode: 1,
          );
        }
        return CommandResult(
          succeeded: true,
          payloadType: 'LauncherShareSyncView',
          schemaVersion: 2,
          payloadJson: jsonEncode(_syncPayload),
        );
      }
      if (argv[1] == 'preview') {
        return CommandResult(
          succeeded: true,
          payloadType: 'LauncherSharePreviewView',
          schemaVersion: 2,
          payloadJson: jsonEncode(_previewPayload),
        );
      }
    }
    return super.runCommand(argv);
  }
}

Future<LauncherController> _pumpSharingPage(
  WidgetTester tester,
  _SharingGateway gateway,
) async {
  tester.view.physicalSize = const Size(1440, 1200);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.resetPhysicalSize);
  addTearDown(tester.view.resetDevicePixelRatio);
  final controller = LauncherController(gateway);
  await tester.pumpWidget(
    PrismApp(
      theme: buildLauncherTheme(),
      home: SharingPage(controller: controller),
    ),
  );
  await tester.pump(const Duration(milliseconds: 500));
  return controller;
}

void main() {
  testWidgets('decodes typed share payloads and gates auto-apply on follow', (
    tester,
  ) async {
    final gateway = _SharingGateway();
    final controller = await _pumpSharingPage(tester, gateway);

    expect(find.text('Coop'), findsWidgets);
    expect(find.text('OWNED'), findsOneWidget);
    expect(find.text('Current'), findsOneWidget);
    expect(find.textContaining('Default · 1.2'), findsOneWidget);

    await tester.enterText(
      find.byType(TextField).first,
      'https://feeds.example/coop.rlshare',
    );
    await tester.tap(find.text('Preview'));
    await tester.pump(const Duration(milliseconds: 100));

    expect(find.text('Feed Profile'), findsOneWidget);
    expect(find.text('CAN APPLY'), findsOneWidget);
    expect(find.textContaining('https://cdn.example/'), findsOneWidget);
    expect(find.text('Mod A'), findsOneWidget);

    final followFinder = find.byKey(const ValueKey('sharing-follow-switch'));
    final autoApplyFinder = find.byKey(
      const ValueKey('sharing-auto-apply-switch'),
    );
    await tester.ensureVisible(followFinder);
    await tester.pump();
    expect(tester.widget<Switch>(followFinder).value, isFalse);
    expect(tester.widget<Switch>(autoApplyFinder).onChanged, isNull);

    await tester.tap(followFinder);
    await tester.pump();
    await tester.ensureVisible(autoApplyFinder);
    await tester.pump();
    expect(tester.widget<Switch>(followFinder).value, isTrue);
    await tester.tap(autoApplyFinder);
    await tester.pump();
    expect(tester.widget<Switch>(autoApplyFinder).value, isTrue);

    await tester.ensureVisible(find.text('Join'));
    await tester.pump();
    await tester.tap(find.text('Join'));
    await tester.pump(const Duration(milliseconds: 500));

    var imports = gateway.startedCommands
        .where(
          (argv) =>
              argv.length > 1 && argv[0] == 'share' && argv[1] == 'import',
        )
        .toList();
    expect(imports, hasLength(1));
    expect(imports.single, contains('--follow'));
    expect(imports.single, contains('--auto-apply'));

    await tester.ensureVisible(find.text('Preview'));
    await tester.pump();
    await tester.tap(find.text('Preview'));
    await tester.pump(const Duration(milliseconds: 100));
    expect(tester.widget<Switch>(followFinder).value, isFalse);
    expect(tester.widget<Switch>(autoApplyFinder).value, isFalse);

    await tester.ensureVisible(followFinder);
    await tester.pump();
    await tester.tap(followFinder);
    await tester.pump();
    await tester.ensureVisible(find.text('Join'));
    await tester.pump();
    await tester.tap(find.text('Join'));
    await tester.pump(const Duration(milliseconds: 500));

    imports = gateway.startedCommands
        .where(
          (argv) =>
              argv.length > 1 && argv[0] == 'share' && argv[1] == 'import',
        )
        .toList();
    expect(imports, hasLength(2));
    expect(imports.last, contains('--follow'));
    expect(imports.last, isNot(contains('--auto-apply')));
    controller.dispose();
  });

  testWidgets('surfaces feed-check errors and clears them on success', (
    tester,
  ) async {
    final gateway = _SharingGateway(failFeedCheck: true, emptyProfiles: true);
    final controller = await _pumpSharingPage(tester, gateway);

    expect(find.text('Feed unreachable'), findsOneWidget);

    gateway.failFeedCheck = false;
    await tester.tap(find.text('Reload'));
    await tester.pump(const Duration(milliseconds: 500));

    expect(find.text('Feed unreachable'), findsNothing);
    expect(find.text('Current'), findsOneWidget);
    controller.dispose();
  });

  testWidgets(
    'shows a contract error instead of crashing on unsupported schema',
    (tester) async {
      final gateway = _SharingGateway(listSchemaVersion: 99);
      final controller = await _pumpSharingPage(tester, gateway);

      expect(find.textContaining('PAYLOAD_SCHEMA_UNSUPPORTED'), findsOneWidget);
      controller.dispose();
    },
  );
}
