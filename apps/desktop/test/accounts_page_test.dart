import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/accounts_page.dart';
import 'package:rook_desktop/src/ui/theme.dart';

class _ProviderGateway extends FakeLauncherGateway {
  final List<List<String>> started = [];

  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    if (argv.length == 2 && argv[0] == 'account' && argv[1] == 'list') {
      return CommandResult(
        succeeded: true,
        payloadType: 'LauncherAccountList',
        schemaVersion: 2,
        payloadJson:
            '{"accounts":[],"selectedAccountId":null,"providers":[{"id":"first","displayName":"First Login"},{"id":"second","displayName":"Second Login"}]}',
      );
    }
    return super.runCommand(argv);
  }

  @override
  Future<String> startCommand(List<String> argv) async {
    started.add(List<String>.from(argv));
    return 'operation-1';
  }
}

void main() {
  testWidgets('accounts page offers the daemon-reported online providers', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(1440, 1000);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);
    final gateway = _ProviderGateway();
    final controller = LauncherController(gateway);

    await tester.pumpWidget(
      PrismApp(
        theme: buildLauncherTheme(),
        home: AccountsPage(controller: controller),
      ),
    );
    await tester.pump(const Duration(milliseconds: 500));

    expect(find.text('First Login'), findsOneWidget);
    expect(find.text('Second Login'), findsOneWidget);
    expect(find.text('Microsoft'), findsNothing);
    expect(find.text('Ely.by'), findsNothing);

    await tester.tap(find.text('Second Login'));
    await tester.pump();

    expect(gateway.started, [
      ['account', 'login', 'second'],
    ]);
  });
}
