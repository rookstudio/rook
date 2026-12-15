import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/party_page.dart';
import 'package:rook_desktop/src/ui/theme.dart';

class _PartyGateway extends FakeLauncherGateway {
  final List<List<String>> partyCommands = [];

  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    if (argv.isNotEmpty && argv.first == 'party') {
      partyCommands.add(List<String>.from(argv));
      if (argv.length >= 2 && argv[1] == 'status') {
        return CommandResult(
          succeeded: true,
          fields: [CommandField(label: 'Sessions', value: '1')],
          payloadType: 'NetplaySessionsView',
          schemaVersion: 2,
          payloadJson: '{"sessions":[{"sessionId":"0123456789abcdef","role":"host","gameId":"minecraft","operationId":"party:0123456789abcdef","code":"RLPARTY1:test","address":"","port":25565,"udpPort":25566,"expiresAt":"2026-12-07T00:00:00Z","status":"running","path":"direct","rttMs":24,"connections":1,"sentBytes":123456,"receivedBytes":654321,"relay":"https://relay.example","connectionState":"connected","reconnects":0,"peers":[{"id":"aabbccddeeff00112233445566778899aabbccddeeff00112233445566778899","state":"pending","connected":false},{"id":"11223344556677889900aabbccddeeff11223344556677889900aabbccddeeff","state":"approved","connected":true}]}]}',
        );
      }
      if (argv.length >= 2 && argv[1] == 'host') {
        return CommandResult(
          succeeded: true,
          fields: [
            CommandField(label: 'Session', value: '0123456789abcdef'),
            CommandField(label: 'Code', value: 'RLPARTY1:test'),
          ],
        );
      }
      if (argv.length >= 2 && argv[1] == 'leave') {
        return CommandResult(succeeded: true);
      }
    }
    return super.runCommand(argv);
  }
}

void main() {
  testWidgets('Play together hosts through the daemon command surface', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(1440, 1000);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);
    final gateway = _PartyGateway();
    final controller = LauncherController(gateway);
    await tester.pumpWidget(
      PrismApp(
        theme: buildLauncherTheme(),
        home: PartyPage(controller: controller),
      ),
    );
    await tester.pump(const Duration(milliseconds: 500));

    expect(find.text('Play together'), findsOneWidget);
    expect(find.text('Host a game'), findsOneWidget);
    expect(find.text('Join a session'), findsOneWidget);
    expect(find.textContaining('0123456789abcdef'), findsWidgets);
    expect(find.textContaining('direct · 24 ms'), findsOneWidget);
    expect(find.text('2 peers · 1 pending · 1 approved'), findsOneWidget);
    expect(find.text('aabbccddeeff · pending'), findsOneWidget);
    expect(find.text('112233445566 · approved · connected'), findsOneWidget);

    await tester.tap(find.text('Approve'));
    await tester.pump(const Duration(milliseconds: 500));

    const peerId =
        'aabbccddeeff00112233445566778899aabbccddeeff00112233445566778899';
    expect(
      gateway.partyCommands.any(
        (argv) => argv.join(' ') == 'party approve 0123456789abcdef $peerId',
      ),
      isTrue,
    );

    await tester.ensureVisible(find.byKey(const Key('admission-switch')));
    await tester.drag(
      find.byKey(const Key('admission-switch')),
      const Offset(40, 0),
    );
    await tester.pump();
    expect(
      tester.widget<Switch>(find.byKey(const Key('admission-switch'))).value,
      isTrue,
    );

    await tester.enterText(find.byKey(const Key('host-game')), 'minecraft');
    await tester.pump();
    await tester.tap(find.text('Host in daemon'));
    await tester.pump(const Duration(milliseconds: 500));

    final host = gateway.partyCommands.firstWhere((argv) => argv[1] == 'host');
    expect(host, contains('--background'));
    expect(host, contains('--game'));
    expect(host, contains('minecraft'));
    expect(host, contains('--admission'));
    expect(find.textContaining('Invite created'), findsOneWidget);
    expect(find.textContaining('RLPARTY1:test'), findsWidgets);
  });
}
