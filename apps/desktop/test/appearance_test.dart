import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:rook_desktop/src/domain/appearance.dart';
import 'package:rook_desktop/src/ui/localizations.dart';
import 'package:rook_desktop/src/ui/theme.dart';

void main() {
  test('reads a theme package payload and overrides its tokens', () {
    final appearance = LauncherAppearance.fromCurrentPayload({
      'current': {
        'id': 'theme.night',
        'version': '1.0.0',
        'kind': 'theme',
        'displayName': 'Night',
        'payloadJson': jsonEncode({
          'colors': {'primary': '#112233', 'surface': '#010203'},
        }),
      },
    });

    expect(appearance, isNotNull);
    expect(appearance!.isTheme, isTrue);
    expect(appearance.colors['primary'], '#112233');

    final theme = buildLauncherTheme(appearance);
    expect(theme.colorScheme.primary.toARGB32(), 0xFF112233);
    expect(theme.colorScheme.surface.toARGB32(), 0xFF010203);
    expect(theme.colorScheme.secondary, launcherScheme.secondary);
  });

  test('a locale package changes only the shared-control labels', () {
    final appearance = LauncherAppearance.fromCurrentPayload({
      'current': {
        'id': 'locale.de',
        'version': '1.0.0',
        'kind': 'locale',
        'payloadJson': jsonEncode({
          'locale': 'de-DE',
          'strings': {'back': 'Zurück', 'cancel': 'Abbrechen'},
        }),
      },
    });

    final localizations = LauncherUiLocalizations(appearance!.strings);
    expect(localizations.back, 'Zurück');
    expect(localizations.cancel, 'Abbrechen');
    expect(localizations.close, 'Close');
  });

  test('a missing or malformed current pointer leaves the built-in appearance', () {
    expect(LauncherAppearance.fromCurrentPayload(null), isNull);
    expect(LauncherAppearance.fromCurrentPayload({'current': null}), isNull);
    expect(
      LauncherAppearance.fromCurrentPayload({
        'current': {'id': 'x', 'version': '1', 'kind': 'theme', 'payloadJson': '{'},
      }),
      isNull,
    );
  });
}
