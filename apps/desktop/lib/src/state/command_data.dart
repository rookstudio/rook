import 'dart:convert';

import 'package:rook_desktop/src/domain/payloads.g.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';

/// Raised when a result claims a built-in payload contract this shell cannot
/// safely decode. A newer daemon must not be rendered as if its shape matched.
class PayloadContractException implements Exception {
  const PayloadContractException(this.code, this.message);

  final String code;
  final String message;

  @override
  String toString() => '$code: $message';
}

/// Decoded JSON helpers for [CommandResult]. The wire keeps payloads as JSON so
/// the product contract can grow without changing the gRPC schema.
Map<String, dynamic>? decodeJsonObject(String json) {
  final text = json.trim();
  if (text.isEmpty || text == 'null') return null;
  try {
    final value = jsonDecode(text);
    return value is Map<String, dynamic> ? value : null;
  } catch (_) {
    return null;
  }
}

Map<String, dynamic>? commandPayload(CommandResult result) =>
    decodeJsonObject(result.payloadJson);

/// The typed payload of [result] when the daemon named a built-in contract.
///
/// Official module payloads are part of the generated registry. A third-party
/// module payload type is not: the shell returns the raw map for it so a game
/// adapter can decode its own shape. A known type whose `schemaVersion` is newer
/// than this shell understands is refused instead of being silently coerced.
Object? typedCommandPayload(CommandResult result) {
  final payload = commandPayload(result);
  if (payload == null) return null;
  final type = result.payloadType.trim();
  if (type.isEmpty) return payload;
  final supported = payloadSchemaVersions[type];
  if (supported == null) return payload;
  if (result.schemaVersion > supported) {
    throw PayloadContractException(
      'PAYLOAD_SCHEMA_UNSUPPORTED',
      'The daemon returned $type schema ${result.schemaVersion}; '
          'this shell understands $supported.',
    );
  }
  return decodeTypedPayload(type, payload) ?? payload;
}

Map<String, dynamic>? commandData(CommandResult result) =>
    decodeJsonObject(result.dataJson);

List<Map<String, dynamic>> objectList(Object? value) {
  if (value is! List) return const [];
  return [
    for (final item in value)
      if (item is Map<String, dynamic>) item,
  ];
}

String text(Object? value, [String fallback = '']) =>
    value is String ? value : value?.toString() ?? fallback;

int integer(Object? value, [int fallback = 0]) => switch (value) {
  int number => number,
  num number => number.toInt(),
  String text => int.tryParse(text) ?? fallback,
  _ => fallback,
};

bool boolean(Object? value, [bool fallback = false]) => switch (value) {
  bool flag => flag,
  String text => text.toLowerCase() == 'true',
  _ => fallback,
};

Map<String, String> fieldMap(List<CommandField> fields) => {
  for (final field in fields) field.label: field.value,
};
