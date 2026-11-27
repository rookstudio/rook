import 'package:relauncher_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:relauncher_desktop/src/backend/grpc_launcher_gateway.dart';
import 'package:relauncher_desktop/src/backend/launcher_gateway.dart';

/// Chooses the real daemon or the explicitly requested fake backend. A packaged
/// build sets `RL_REQUIRE_DAEMON=1`: a failed handshake is then an error, never
/// a silent switch to a lipstick-on-a-pig fake that looks live.
class BackendResolver {
  const BackendResolver();

  Future<LauncherGateway> resolve({
    bool requireDaemon = false,
    String requested = const String.fromEnvironment(
      'RL_BACKEND',
      defaultValue: 'auto',
    ),
    Future<LauncherGateway> Function()? grpcFactory,
    LauncherGateway Function()? fakeFactory,
  }) async {
    if (requested == 'fake' && !requireDaemon) {
      return (fakeFactory ?? FakeLauncherGateway.new)();
    }
    if (requested == 'fake' && requireDaemon) {
      throw StateError(
        'RL_BACKEND=fake was requested but this package requires the real daemon.',
      );
    }

    final LauncherGateway gateway = grpcFactory == null
        ? GrpcLauncherGateway()
        : await grpcFactory();
    try {
      await gateway
          .hello()
          .timeout(const Duration(seconds: 2));
      return gateway;
    } catch (error) {
      if (gateway is GrpcLauncherGateway) {
        await gateway.dispose();
      }
      if (requireDaemon) {
        throw StateError(
          'The local relaunchd did not answer its handshake: $error',
        );
      }
      return (fakeFactory ?? FakeLauncherGateway.new)();
    }
  }
}
