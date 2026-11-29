import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:relauncher_desktop/src/domain/payloads.g.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/command_data.dart';

CommandResult result({
  required String type,
  required int version,
  required Object payload,
}) =>
    CommandResult(
      succeeded: true,
      payloadType: type,
      schemaVersion: version,
      payloadJson: jsonEncode(payload),
    );

void main() {
  test('a built-in payload decodes to its generated model', () {
    final decoded = typedCommandPayload(result(
      type: 'LauncherAccountList',
      version: 1,
      payload: {
        'accounts': [
          {
            'id': 'offline:alice',
            'provider': 'offline',
            'username': 'alice',
            'offline': true,
            'selected': true,
          },
        ],
        'selectedAccountId': 'offline:alice',
      },
    ));

    expect(decoded, isA<LauncherAccountList>());
    final list = decoded! as LauncherAccountList;
    expect(list.selectedAccountId, 'offline:alice');
    expect(list.accounts.single.username, 'alice');
    expect(list.accounts.single.offline, isTrue);
  });

  test('a newer built-in schema is refused, not coerced', () {
    expect(
      () => typedCommandPayload(result(
        type: 'LauncherAccountList',
        version: 99,
        payload: const {'accounts': []},
      )),
      throwsA(isA<PayloadContractException>()),
    );
  });

  test('an external module payload stays raw', () {
    final decoded = typedCommandPayload(result(
      type: 'TerrariaStatus',
      version: 1,
      payload: const {'installed': true},
    ));
    expect(decoded, isA<Map<String, dynamic>>());
    expect((decoded! as Map<String, dynamic>)['installed'], isTrue);
  });

  test('generated schema versions cover every root', () {
    expect(payloadSchemaVersions, isNotEmpty);
    for (final version in payloadSchemaVersions.values) {
      expect(version, greaterThanOrEqualTo(1));
    }
  });
}
