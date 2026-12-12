import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:rook_desktop/src/backend/grpc_launcher_gateway.dart';
import 'package:rook_desktop/src/backend/launcher_gateway.dart';

void main() {
  test('the desktop keeps the historical port when ROOKD_PORT is absent', () {
    expect(daemonPortFromEnvironment(environment: const {}), 47654);
    expect(
      daemonPortFromEnvironment(environment: const {'ROOKD_PORT': ''}),
      47654,
    );
  });

  test('ROOKD_PORT selects an isolated edge', () {
    expect(
      daemonPortFromEnvironment(environment: const {'ROOKD_PORT': '50051'}),
      50051,
    );
  });

  test('a malformed ROOKD_PORT fails instead of falling back', () {
    for (final value in const ['0', '65536', 'not-a-port']) {
      expect(
        () => daemonPortFromEnvironment(
          environment: {'ROOKD_PORT': value},
        ),
        throwsA(
          isA<LauncherException>()
              .having((error) => error.code, 'code', 'DAEMON_PORT_INVALID'),
        ),
      );
    }
  });

  test('a developer profile token is read beside the profile daemon', () {
    final profile = Directory.systemTemp.createTempSync('rook-profile-');
    addTearDown(() => profile.deleteSync(recursive: true));
    final token = 'a' * 64;
    Directory('${profile.path}/run/rook').createSync(recursive: true);
    File('${profile.path}/run/rook/daemon.token').writeAsStringSync(token);

    expect(
      readDaemonToken(environment: {'RL_PROFILE': profile.path}),
      token,
    );
  });
}
