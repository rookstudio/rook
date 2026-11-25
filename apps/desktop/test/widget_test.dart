import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:prism_ui/prism_ui.dart';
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

  testWidgets('instance management asks before deleting', (tester) async {
    tester.view.physicalSize = const Size(1440, 1000);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);

    final gateway = FakeLauncherGateway();
    await tester.pumpWidget(ReLauncherApp(gateway: gateway));
    await tester.pump(const Duration(milliseconds: 500));

    final manage = find.byTooltip('Manage instance').last;
    await tester.ensureVisible(manage);
    await tester.tap(manage);
    await tester.pumpAndSettle();
    expect(find.text('Delete instance'), findsOneWidget);

    await tester.tap(find.text('Delete instance'));
    await tester.pumpAndSettle();
    expect(
      find.textContaining('Tap again to delete Fabric Lab'),
      findsOneWidget,
    );
  });

  testWidgets('mods sheet searches and adds a compatible mod', (tester) async {
    tester.view.physicalSize = const Size(1440, 1000);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);

    final gateway = FakeLauncherGateway();
    await tester.pumpWidget(ReLauncherApp(gateway: gateway));
    await tester.pump(const Duration(milliseconds: 500));

    final manage = find.byTooltip('Manage instance').last;
    await tester.ensureVisible(manage);
    await tester.tap(manage);
    await tester.pumpAndSettle();
    await tester.tap(find.text('Manage mods'));
    await tester.pumpAndSettle();

    expect(find.text('Mods · Fabric Lab'), findsOneWidget);
    await tester.enterText(find.byType(TextField).first, 'sodium');
    await tester.tap(find.text('Search'));
    await tester.pumpAndSettle();
    expect(find.text('Sodium'), findsOneWidget);
    await tester.tap(find.text('Add').first);
    await tester.pumpAndSettle();
  });

  testWidgets('setup can create a Fabric instance with the recommended build', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(1440, 1000);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);

    final gateway = FakeLauncherGateway(seeded: false);
    await tester.pumpWidget(ReLauncherApp(gateway: gateway));
    await tester.pump(const Duration(milliseconds: 500));

    await tester.tap(find.text('Create account'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Fabric'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Create instance'));
    await tester.pumpAndSettle();

    expect(find.textContaining('Fabric 0.20.1'), findsWidgets);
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
