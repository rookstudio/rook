import 'dart:convert';

import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';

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
