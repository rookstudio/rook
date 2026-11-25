import 'package:flutter/widgets.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:relauncher_desktop/src/backend/launcher_gateway.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/launcher_shell.dart';
import 'package:relauncher_desktop/src/ui/localizations.dart';
import 'package:relauncher_desktop/src/ui/theme.dart';

/// The root widget. In production [gateway] is omitted and the app uses the fake
/// backend for this phase; tests inject a deterministic gateway.
class ReLauncherApp extends StatefulWidget {
  const ReLauncherApp({super.key, this.gateway});

  final LauncherGateway? gateway;

  @override
  State<ReLauncherApp> createState() => _ReLauncherAppState();
}

class _ReLauncherAppState extends State<ReLauncherApp> {
  late final LauncherController _controller;

  @override
  void initState() {
    super.initState();
    _controller = LauncherController(widget.gateway ?? FakeLauncherGateway());
    _controller.load();
  }

  @override
  void dispose() {
    _controller.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return PrismApp(
      title: 'ReLauncher',
      debugShowCheckedModeBanner: false,
      themeMode: ThemeMode.dark,
      theme: buildLauncherTheme(),
      darkTheme: buildLauncherTheme(),
      localizationsDelegates: const [LauncherUiDelegate()],
      builder: (context, child) {
        final size = MediaQuery.sizeOf(context);
        return ViewScope(
          size: size,
          isMobile: size.width < 900,
          child: child ?? const SizedBox.shrink(),
        );
      },
      home: LauncherShell(controller: _controller),
    );
  }
}
