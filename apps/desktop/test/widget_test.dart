import 'package:flutter_test/flutter_test.dart';
import 'package:relauncher_desktop/src/app.dart';
import 'package:relauncher_desktop/src/backend/fake_launcher_gateway.dart';

void main() {
  testWidgets('home renders the fake overview and installs through consent',
      (tester) async {
    final gateway = FakeLauncherGateway(
      installStep: const Duration(milliseconds: 5),
    );
    await tester.pumpWidget(ReLauncherApp(gateway: gateway));
    await tester.pump(const Duration(milliseconds: 300));

    expect(find.text('ReLauncher'), findsOneWidget);
    expect(find.text('Survival'), findsOneWidget);
    expect(find.text('Fabric Lab'), findsOneWidget);
    expect(find.text('Steve'), findsOneWidget);
    expect(find.text('FAKE BACKEND'), findsOneWidget);

    final install = find.text('Install').first;
    await tester.ensureVisible(install);
    await tester.tap(install);
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 250));

    expect(find.text('Review install'), findsOneWidget);
    expect(find.textContaining('piston-meta.mojang.com'), findsOneWidget);

    await tester.tap(find.text('Approve & install'));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 300));
    await tester.pump(const Duration(milliseconds: 300));

    expect(find.textContaining('succeeded'), findsOneWidget);
    expect(find.text('INSTALLED'), findsWidgets);
  });
}
