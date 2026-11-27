import 'package:flutter_test/flutter_test.dart';
import 'package:relauncher_desktop/src/backend/backend_resolver.dart';
import 'package:relauncher_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';

class _FailingGateway extends FakeLauncherGateway {
  @override
  Future<HelloResponse> hello() async {
    throw StateError('daemon is not there');
  }
}

void main() {
  test('a package that requires the daemon never falls back to fake', () async {
    final resolver = const BackendResolver();

    await expectLater(
      resolver.resolve(
        requireDaemon: true,
        grpcFactory: () async => _FailingGateway(),
        fakeFactory: FakeLauncherGateway.new,
      ),
      throwsA(isA<StateError>()),
    );
  });

  test('development still falls back to fake when the daemon is absent', () async {
    final resolver = const BackendResolver();

    final gateway = await resolver.resolve(
      requireDaemon: false,
      grpcFactory: () async => _FailingGateway(),
      fakeFactory: FakeLauncherGateway.new,
    );

    expect(gateway, isA<FakeLauncherGateway>());
  });

  test('requiring the daemon also refuses an explicitly fake backend', () async {
    final resolver = const BackendResolver();

    await expectLater(
      resolver.resolve(requireDaemon: true, requested: 'fake'),
      throwsA(isA<StateError>()),
    );
  });
}
