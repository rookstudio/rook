import 'dart:convert';

/// One installed data-only package selected by `rl asset apply`.
///
/// The package has no code: [kind] is `theme` or `locale`, [colors] are
/// `#RRGGBB`/`#AARRGGBB` tokens, and [strings] are the locale's shared-control
/// labels. The desktop validates only the shape it understands; the CLI already
/// validated the archive and payload.
class LauncherAppearance {
  const LauncherAppearance({
    required this.id,
    required this.version,
    required this.kind,
    this.displayName = '',
    this.colors = const {},
    this.strings = const {},
    this.locale,
    this.fontFamily,
  });

  final String id;
  final String version;
  final String kind;
  final String displayName;
  final Map<String, String> colors;
  final Map<String, String> strings;
  final String? locale;
  final String? fontFamily;

  bool get isTheme => kind == 'theme';
  bool get isLocale => kind == 'locale';

  /// Reads the `rl asset current` payload. A null/empty current selection or a
  /// malformed entry returns null so the shell keeps its built-in appearance.
  static LauncherAppearance? fromCurrentPayload(Map<String, dynamic>? payload) {
    final current = payload?['current'];
    if (current is! Map) return null;
    final id = current['id'];
    final version = current['version'];
    final kind = current['kind'];
    final raw = current['payloadJson'];
    if (id is! String || version is! String || kind is! String || raw is! String) {
      return null;
    }

    Object? decoded;
    try {
      decoded = jsonDecode(raw);
    } on FormatException {
      return null;
    }
    if (decoded is! Map) return null;

    final colors = <String, String>{};
    final rawColors = decoded['colors'];
    if (rawColors is Map) {
      for (final entry in rawColors.entries) {
        if (entry.key is String && entry.value is String) {
          colors[entry.key as String] = entry.value as String;
        }
      }
    }

    final strings = <String, String>{};
    final rawStrings = decoded['strings'];
    if (rawStrings is Map) {
      for (final entry in rawStrings.entries) {
        if (entry.key is String && entry.value is String) {
          strings[entry.key as String] = entry.value as String;
        }
      }
    }

    return LauncherAppearance(
      id: id,
      version: version,
      kind: kind,
      displayName: current['displayName'] is String
          ? current['displayName'] as String
          : id,
      colors: colors,
      strings: strings,
      locale: decoded['locale'] is String ? decoded['locale'] as String : null,
      fontFamily: decoded['fontFamily'] is String
          ? decoded['fontFamily'] as String
          : null,
    );
  }
}
