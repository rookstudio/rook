import 'package:material_ui/material_ui.dart';
import 'package:relauncher_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:relauncher_desktop/src/backend/launcher_gateway.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/launcher_home.dart';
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
    return MaterialApp(
      title: 'ReLauncher',
      debugShowCheckedModeBanner: false,
      theme: buildLauncherTheme(),
      home: LauncherHome(controller: _controller),
    );
  }
}
