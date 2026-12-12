import 'package:flutter/widgets.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/appearance.dart';

/// ReClash's dark surface ladder, tuned for a launcher: near-black page,
/// raised green-grey cards, and a mint accent that reads as "ready".
const launcherScheme = ColorScheme(
  brightness: Brightness.dark,
  primary: Color(0xFF7CE7A0),
  onPrimary: Color(0xFF06140B),
  primaryContainer: Color(0xFF1B3A26),
  onPrimaryContainer: Color(0xFFC9FAD8),
  secondary: Color(0xFFA9C7FF),
  onSecondary: Color(0xFF071426),
  secondaryContainer: Color(0xFF1A2A44),
  onSecondaryContainer: Color(0xFFD8E5FF),
  tertiary: Color(0xFFFFC46B),
  onTertiary: Color(0xFF251604),
  tertiaryContainer: Color(0xFF3D2A0C),
  onTertiaryContainer: Color(0xFFFFE1B0),
  error: Color(0xFFFF8A8A),
  onError: Color(0xFF2A0505),
  errorContainer: Color(0xFF4A1414),
  onErrorContainer: Color(0xFFFFD6D6),
  surface: Color(0xFF090C0A),
  onSurface: Color(0xFFF1F5F1),
  surfaceDim: Color(0xFF060807),
  surfaceBright: Color(0xFF2B332D),
  surfaceContainerLowest: Color(0xFF050706),
  surfaceContainerLow: Color(0xFF0F1411),
  surfaceContainer: Color(0xFF151B17),
  surfaceContainerHigh: Color(0xFF1E2620),
  surfaceContainerHighest: Color(0xFF2A342C),
  onSurfaceVariant: Color(0xFFA6B2A9),
  outline: Color(0xFF66736A),
  outlineVariant: Color(0xFF303B33),
  shadow: Color(0xFF000000),
  scrim: Color(0xCC000000),
  inverseSurface: Color(0xFFE4EAE4),
  onInverseSurface: Color(0xFF111712),
  inversePrimary: Color(0xFF176B35),
  surfaceTint: Color(0xFF7CE7A0),
);

/// One dark theme for every platform. The shell uses the platform font so
/// Linux, macOS and Windows each feel native; technical labels use the
/// platform's monospace family. An applied data-only theme package overrides
/// only the color tokens it declares; every other token keeps the built-in
/// scheme.
ThemeData buildLauncherTheme([LauncherAppearance? appearance]) {
  final colors = appearance?.isTheme == true ? appearance!.colors : const <String, String>{};
  Color read(String token, Color fallback) {
    final value = colors[token];
    if (value == null) return fallback;
    final parsed = _parseColor(value);
    return parsed ?? fallback;
  }

  final scheme = launcherScheme.copyWith(
    primary: read('primary', launcherScheme.primary),
    onPrimary: read('onPrimary', launcherScheme.onPrimary),
    primaryContainer: read('primaryContainer', launcherScheme.primaryContainer),
    onPrimaryContainer: read('onPrimaryContainer', launcherScheme.onPrimaryContainer),
    secondary: read('secondary', launcherScheme.secondary),
    onSecondary: read('onSecondary', launcherScheme.onSecondary),
    secondaryContainer: read('secondaryContainer', launcherScheme.secondaryContainer),
    onSecondaryContainer: read('onSecondaryContainer', launcherScheme.onSecondaryContainer),
    tertiary: read('tertiary', launcherScheme.tertiary),
    onTertiary: read('onTertiary', launcherScheme.onTertiary),
    tertiaryContainer: read('tertiaryContainer', launcherScheme.tertiaryContainer),
    onTertiaryContainer: read('onTertiaryContainer', launcherScheme.onTertiaryContainer),
    error: read('error', launcherScheme.error),
    onError: read('onError', launcherScheme.onError),
    errorContainer: read('errorContainer', launcherScheme.errorContainer),
    onErrorContainer: read('onErrorContainer', launcherScheme.onErrorContainer),
    surface: read('surface', launcherScheme.surface),
    onSurface: read('onSurface', launcherScheme.onSurface),
    surfaceDim: read('surfaceDim', launcherScheme.surfaceDim),
    surfaceBright: read('surfaceBright', launcherScheme.surfaceBright),
    surfaceContainerLowest: read('surfaceContainerLowest', launcherScheme.surfaceContainerLowest),
    surfaceContainerLow: read('surfaceContainerLow', launcherScheme.surfaceContainerLow),
    surfaceContainer: read('surfaceContainer', launcherScheme.surfaceContainer),
    surfaceContainerHigh: read('surfaceContainerHigh', launcherScheme.surfaceContainerHigh),
    surfaceContainerHighest: read('surfaceContainerHighest', launcherScheme.surfaceContainerHighest),
    onSurfaceVariant: read('onSurfaceVariant', launcherScheme.onSurfaceVariant),
    outline: read('outline', launcherScheme.outline),
    outlineVariant: read('outlineVariant', launcherScheme.outlineVariant),
    shadow: read('shadow', launcherScheme.shadow),
    scrim: read('scrim', launcherScheme.scrim),
    inverseSurface: read('inverseSurface', launcherScheme.inverseSurface),
    onInverseSurface: read('onInverseSurface', launcherScheme.onInverseSurface),
    inversePrimary: read('inversePrimary', launcherScheme.inversePrimary),
    surfaceTint: read('surfaceTint', launcherScheme.surfaceTint),
  );

  return ThemeData(
    colorScheme: scheme,
    fontFamily: appearance?.fontFamily,
    fontFamilyFallback: const ['Noto Sans', 'DejaVu Sans', 'Arial'],
    scaffoldBackgroundColor: scheme.surface,
    visualDensity: VisualDensity.compact,
  );
}

Color? _parseColor(String value) {
  final hex = value.startsWith('#') ? value.substring(1) : value;
  if (hex.length != 6 && hex.length != 8) return null;
  final parsed = int.tryParse(hex, radix: 16);
  if (parsed == null) return null;
  return Color(hex.length == 6 ? 0xFF000000 | parsed : parsed);
}

const launcherAccent = Color(0xFF7CE7A0);
const launcherAccentDeep = Color(0xFF3D9B62);
const launcherWarm = Color(0xFFFFC46B);
const launcherViolet = Color(0xFFA9C7FF);
