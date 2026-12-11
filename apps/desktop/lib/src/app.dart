import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/backend/backend_resolver.dart';
import 'package:rook_desktop/src/backend/launcher_gateway.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';
import 'package:rook_desktop/src/ui/launcher_shell.dart';
import 'package:rook_desktop/src/ui/localizations.dart';
import 'package:rook_desktop/src/ui/theme.dart';

/// The root widget. With no injected gateway, the app first tries the local
/// gRPC daemon and falls back to the in-process fake when it is not running.
class RookApp extends StatelessWidget {
  const RookApp({super.key, this.gateway});

  final LauncherGateway? gateway;

  @override
  Widget build(BuildContext context) {
    return gateway == null
        ? const _BackendLoader()
        : _ConnectedLauncher(gateway: gateway!);
  }
}

class _BackendLoader extends StatefulWidget {
  const _BackendLoader();

  @override
  State<_BackendLoader> createState() => _BackendLoaderState();
}

class _BackendLoaderState extends State<_BackendLoader> {
  late final Future<LauncherGateway> _gateway = const BackendResolver()
      .resolve(requireDaemon: const bool.fromEnvironment('RL_REQUIRE_DAEMON'));

  @override
  Widget build(BuildContext context) {
    return FutureBuilder<LauncherGateway>(
      future: _gateway,
      builder: (context, snapshot) {
        final gateway = snapshot.data;
        if (gateway != null) return _ConnectedLauncher(gateway: gateway);
        if (snapshot.hasError) {
          return _BootScreen(
            title: 'Could not start a backend',
            body: snapshot.error.toString(),
          );
        }
        return const _BootScreen(
          title: 'Connecting to the local daemon',
          body: 'Trying loopback gRPC first, then falling back to the fake backend.',
        );
      },
    );
  }
}

class _ConnectedLauncher extends StatefulWidget {
  const _ConnectedLauncher({required this.gateway});

  final LauncherGateway gateway;

  @override
  State<_ConnectedLauncher> createState() => _ConnectedLauncherState();
}

class _ConnectedLauncherState extends State<_ConnectedLauncher> {
  late final LauncherController _controller;

  @override
  void initState() {
    super.initState();
    _controller = LauncherController(widget.gateway);
    _controller.load();
  }

  @override
  void dispose() {
    _controller.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: _controller,
      builder: (context, _) {
        final appearance = _controller.appearance;
        return PrismApp(
          title: 'Rook',
          debugShowCheckedModeBanner: false,
          themeMode: ThemeMode.dark,
          theme: buildLauncherTheme(appearance),
          darkTheme: buildLauncherTheme(appearance),
          localizationsDelegates: [
            LauncherUiDelegate(appearance?.strings ?? const {}),
          ],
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
      },
    );
  }
}

class _BootScreen extends StatelessWidget {
  const _BootScreen({required this.title, required this.body});

  final String title;
  final String body;

  @override
  Widget build(BuildContext context) {
    return PrismApp(
      title: 'Rook',
      debugShowCheckedModeBanner: false,
      themeMode: ThemeMode.dark,
      theme: buildLauncherTheme(),
      darkTheme: buildLauncherTheme(),
      localizationsDelegates: const [LauncherUiDelegate()],
      home: Builder(builder: _buildBody),
    );
  }

  Widget _buildBody(BuildContext context) {
    final scheme = context.colorScheme;
    return Surface(
      color: scheme.surface,
      child: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 420),
          child: Padding(
            padding: const EdgeInsets.all(28),
            child: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Row(
                  children: [
                    Container(
                      width: 40,
                      height: 40,
                      alignment: Alignment.center,
                      decoration: ShapeDecoration(
                        color: scheme.primary.withValues(alpha: 0.12),
                        shape: AppShape.full,
                      ),
                      child: GlyphIcon(
                        LauncherGlyphs.activity,
                        size: 20,
                        color: scheme.primary,
                      ),
                    ),
                    const SizedBox(width: 12),
                    Expanded(
                      child: Text(
                        title,
                        style: AppTextStyle.title3.of(
                          context,
                          emphasized: true,
                        ),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 18),
                LinearProgressIndicator(
                  backgroundColor: scheme.surfaceContainerHigh,
                  minHeight: 4,
                ),
                const SizedBox(height: 12),
                Text(
                  body,
                  style: AppTextStyle.footnote
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant, height: 1.45),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}
