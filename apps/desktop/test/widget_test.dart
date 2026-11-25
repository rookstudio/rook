import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:relauncher_desktop/src/app.dart';
import 'package:relauncher_desktop/src/backend/fake_launcher_gateway.dart';

void main() {
  testWidgets('home renders the fake overview and installs through consent', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(1440, 1000);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);

    final gateway = FakeLauncherGateway(
      installStep: const Duration(milliseconds: 5),
    );
    await tester.pumpWidget(ReLauncherApp(gateway: gateway));
    await tester.pump(const Duration(milliseconds: 500));

    expect(find.text('ReLauncher'), findsOneWidget);
    expect(find.text('Survival'), findsNWidgets(2));
    expect(find.text('Fabric Lab'), findsOneWidget);
    expect(find.text('Steve'), findsNWidgets(2));
    expect(find.text('FAKE BACKEND'), findsOneWidget);

    final install = find.text('Install').first;
    await tester.ensureVisible(install);
    await tester.tap(install);
    await tester.pumpAndSettle();

    expect(find.text('Review install'), findsOneWidget);
    expect(find.textContaining('piston-meta.mojang.com'), findsOneWidget);

    await tester.tap(find.text('Approve & install'));
    await tester.pumpAndSettle();

    expect(find.text('Install complete'), findsOneWidget);

    await tester.tap(find.text('View'));
    await tester.pump(const Duration(milliseconds: 300));

    expect(find.text('Activity'), findsWidgets);
    expect(find.text('SUCCEEDED'), findsOneWidget);
    expect(find.textContaining('Preparing Fabric Lab'), findsOneWidget);
  });

  testWidgets('empty backend guides account then instance setup', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(1440, 1000);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);

    final gateway = FakeLauncherGateway(seeded: false);
    await tester.pumpWidget(ReLauncherApp(gateway: gateway));
    await tester.pump(const Duration(milliseconds: 500));

    expect(find.text('Create a player'), findsOneWidget);
    expect(find.text('Create account'), findsOneWidget);

    await tester.tap(find.text('Create account'));
    await tester.pumpAndSettle();

    expect(find.text('Create an instance'), findsOneWidget);
    expect(find.text('Create instance'), findsOneWidget);

    await tester.tap(find.text('Create instance'));
    await tester.pumpAndSettle();

    expect(find.text('Finish setup'), findsOneWidget);
    expect(find.text('Test World'), findsNothing);
  });
}
