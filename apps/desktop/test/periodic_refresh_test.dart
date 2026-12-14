import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:rook_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:rook_desktop/src/backend/launcher_gateway.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';

const _interval = Duration(milliseconds: 100);

Overview _overview({required bool installed}) => Overview(
  games: [
    Game(
      id: 'eco:test',
      name: 'Test',
      instances: installed
          ? [
              Instance(
                id: 'default',
                name: 'Installed by another tool',
                gameId: 'eco:test',
                installed: true,
              ),
            ]
          : const [],
    ),
  ],
);

/// The fake's real reads carry production-like delays and its overview is
/// immutable. This override returns the current snapshot immediately and gates
/// one read on demand so an overlapping tick is observable without wall time.
class _RefreshGateway extends FakeLauncherGateway {
  _RefreshGateway({required Overview overview})
    : _current = overview,
      super(seeded: false);

  Overview _current;
  int overviewReads = 0;
  Completer<void>? gate;

  set overview(Overview value) => _current = value;

  @override
  Future<HelloResponse> hello() async => HelloResponse(
    protocolVersion: launcherProtocolVersion,
    daemonVersion: 'test',
    schemaVersion: 1,
  );

  @override
  Future<Overview> getOverview() async {
    overviewReads++;
    final pending = gate;
    if (pending != null) await pending.future;
    return _current.copy();
  }

  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    if (argv.length == 2 && argv[0] == 'asset' && argv[1] == 'current') {
      return CommandResult(succeeded: true, payloadJson: '{}');
    }
    return super.runCommand(argv);
  }
}

void main() {
  testWidgets(
    'a background read surfaces an external change and ends on dispose',
    (tester) async {
      final gateway = _RefreshGateway(overview: _overview(installed: false));
      final controller = LauncherController(
        gateway,
        autoRefreshInterval: _interval,
      );
      await controller.load();

      expect(controller.autoRefreshActive, isTrue);
      expect(controller.overview!.games.single.instances, isEmpty);
      final readsBeforeChange = gateway.overviewReads;

      gateway.overview = _overview(installed: true);
      await tester.pump(_interval);
      await tester.pump();

      expect(gateway.overviewReads, readsBeforeChange + 1);
      expect(
        controller.overview!.games.single.instances.single.name,
        'Installed by another tool',
      );
      expect(controller.error, isNull);

      controller.dispose();
      expect(controller.autoRefreshActive, isFalse);
      // A periodic timer that survived dispose would also fail the test
      // framework's pending-timer check at teardown.
      await tester.pump(const Duration(seconds: 1));
      expect(gateway.overviewReads, readsBeforeChange + 1);
    },
  );

  testWidgets(
    'background reads pause with the lifecycle, skip operations and never overlap',
    (tester) async {
      final gateway = _RefreshGateway(overview: _overview(installed: false));
      final controller = LauncherController(
        gateway,
        autoRefreshInterval: _interval,
      );
      await controller.load();

      controller.didChangeAppLifecycleState(AppLifecycleState.paused);
      final pausedReads = gateway.overviewReads;
      await tester.pump(const Duration(seconds: 1));
      expect(gateway.overviewReads, pausedReads);

      controller.didChangeAppLifecycleState(AppLifecycleState.resumed);
      await tester.pump(_interval);
      await tester.pump();
      expect(gateway.overviewReads, pausedReads + 1);

      final gate = Completer<void>();
      gateway.gate = gate;
      await tester.pump(_interval);
      await tester.pump(_interval);
      expect(
        gateway.overviewReads,
        pausedReads + 2,
        reason: 'a tick that overlaps an in-flight read is skipped',
      );
      gate.complete();
      gateway.gate = null;
      await tester.pump();
      await tester.pump();

      controller.activeOperationId = 'op-1';
      final operationReads = gateway.overviewReads;
      await tester.pump(_interval * 2);
      expect(
        gateway.overviewReads,
        operationReads,
        reason: 'an active operation owns the screen state',
      );
      controller.activeOperationId = null;

      controller.dispose();
    },
  );
}
