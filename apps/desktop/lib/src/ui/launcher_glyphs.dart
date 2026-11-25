import 'package:prism_ui/icons/icons.dart';

/// The launcher's own stroke icons, drawn on prism_ui's 24-unit glyph grid.
abstract final class LauncherGlyphs {
  static const home = Glyph([
    GlyphPath(
      'M3.5 10.8 L12 3.8 L20.5 10.8 V19.6 H14.7 V14.2 H9.3 V19.6 H3.5 Z',
      role: GlyphRole.line,
    ),
  ]);

  static const library = Glyph([
    GlyphBox(4, 4.5, 7.2, 19.5, 1.2, role: GlyphRole.line),
    GlyphBox(9.2, 3.2, 12.4, 19.5, 1.2, role: GlyphRole.line),
    GlyphPath(
      'M14.2 5.3 L17.6 4.2 L21 18.8 L17.6 19.9 Z',
      role: GlyphRole.line,
    ),
  ]);

  static const activity = Glyph([
    GlyphPath(
      'M2.8 12.2 H7.1 L9.3 6.7 L13.1 17.5 L15.6 12.2 H21.2',
      role: GlyphRole.line,
    ),
  ]);

  static const settings = Glyph([
    GlyphCircle(12, 12, 3.2, role: GlyphRole.line),
    GlyphCircle(12, 12, 7.4, role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(12, 2.4),
      GlyphVertex(12, 5.0),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(12, 19.0),
      GlyphVertex(12, 21.6),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(2.4, 12),
      GlyphVertex(5.0, 12),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(19.0, 12),
      GlyphVertex(21.6, 12),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(5.2, 5.2),
      GlyphVertex(7.0, 7.0),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(17.0, 17.0),
      GlyphVertex(18.8, 18.8),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(18.8, 5.2),
      GlyphVertex(17.0, 7.0),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(7.0, 17.0),
      GlyphVertex(5.2, 18.8),
    ], role: GlyphRole.line),
  ]);

  static const play = Glyph([
    GlyphPath(
      'M8.2 5.4 L19.2 12 L8.2 18.6 Z',
      role: GlyphRole.line,
      solid: true,
    ),
  ]);

  static const download = Glyph([
    GlyphPolyline([
      GlyphVertex(12, 3.5),
      GlyphVertex(12, 15.0),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(7.4, 10.6),
      GlyphVertex(12, 15.2),
      GlyphVertex(16.6, 10.6),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(4.0, 18.2),
      GlyphVertex(4.0, 20.2),
      GlyphVertex(20.0, 20.2),
      GlyphVertex(20.0, 18.2),
    ], role: GlyphRole.line),
  ]);

  static const refresh = Glyph([
    GlyphArc(12, 12, 7.2, -1.15, 4.55, role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(17.7, 4.2),
      GlyphVertex(19.6, 8.4),
      GlyphVertex(15.2, 8.0),
    ], role: GlyphRole.line),
  ]);

  static const gamepad = Glyph([
    GlyphPath(
      'M7.4 8.0 H16.6 C19.3 8.0 21.0 9.9 21.0 12.4 V14.3 C21.0 17.4 18.6 19.2 16.7 17.4 L14.6 15.5 H9.4 L7.3 17.4 C5.4 19.2 3.0 17.4 3.0 14.3 V12.4 C3.0 9.9 4.7 8.0 7.4 8.0 Z',
      role: GlyphRole.line,
    ),
    GlyphPolyline([
      GlyphVertex(7.2, 11.3),
      GlyphVertex(7.2, 14.3),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(5.7, 12.8),
      GlyphVertex(8.7, 12.8),
    ], role: GlyphRole.line),
    GlyphCircle(16.3, 11.7, 0.9, role: GlyphRole.line, solid: true),
    GlyphCircle(18.2, 13.6, 0.9, role: GlyphRole.line, solid: true),
  ]);

  static const sun = Glyph([
    GlyphCircle(12, 12, 4.2, role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(12, 2.5),
      GlyphVertex(12, 4.7),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(12, 19.3),
      GlyphVertex(12, 21.5),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(2.5, 12),
      GlyphVertex(4.7, 12),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(19.3, 12),
      GlyphVertex(21.5, 12),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(5.3, 5.3),
      GlyphVertex(6.8, 6.8),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(17.2, 17.2),
      GlyphVertex(18.7, 18.7),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(18.7, 5.3),
      GlyphVertex(17.2, 6.8),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(6.8, 17.2),
      GlyphVertex(5.3, 18.7),
    ], role: GlyphRole.line),
  ]);

  static const person = Glyph([
    GlyphCircle(12, 8.1, 3.2, role: GlyphRole.line),
    GlyphPath(
      'M5.2 20.2 C5.4 16.6 8.0 14.2 12 14.2 C16.0 14.2 18.6 16.6 18.8 20.2',
      role: GlyphRole.line,
    ),
  ]);

  static const sparkle = Glyph([
    GlyphPath(
      'M12 3.2 C12.8 8.2 15.8 11.2 20.8 12 C15.8 12.8 12.8 15.8 12 20.8 C11.2 15.8 8.2 12.8 3.2 12 C8.2 11.2 11.2 8.2 12 3.2 Z',
      role: GlyphRole.line,
    ),
  ]);

  static const folder = Glyph([
    GlyphPath(
      'M3.2 6.4 C3.2 5.6 3.8 5.0 4.6 5.0 H9.2 L11.1 7.2 H19.4 C20.2 7.2 20.8 7.8 20.8 8.6 V18.4 C20.8 19.2 20.2 19.8 19.4 19.8 H4.6 C3.8 19.8 3.2 19.2 3.2 18.4 Z',
      role: GlyphRole.line,
    ),
  ]);

  static const trash = Glyph([
    GlyphPolyline([
      GlyphVertex(4.0, 6.5),
      GlyphVertex(20.0, 6.5),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(9.0, 6.5),
      GlyphVertex(9.6, 3.8),
      GlyphVertex(14.4, 3.8),
      GlyphVertex(15.0, 6.5),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(6.2, 6.5),
      GlyphVertex(7.2, 20.0),
      GlyphVertex(16.8, 20.0),
      GlyphVertex(17.8, 6.5),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(10.2, 10.0),
      GlyphVertex(10.2, 16.5),
    ], role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(13.8, 10.0),
      GlyphVertex(13.8, 16.5),
    ], role: GlyphRole.line),
  ]);

  static const info = Glyph([
    GlyphCircle(12, 12, 8.4, role: GlyphRole.line),
    GlyphCircle(12, 7.6, 1.0, role: GlyphRole.line, solid: true),
    GlyphPolyline([
      GlyphVertex(12, 10.7),
      GlyphVertex(12, 16.6),
    ], role: GlyphRole.line),
  ]);

  static const checkCircle = Glyph([
    GlyphCircle(12, 12, 8.4, role: GlyphRole.line),
    GlyphPolyline([
      GlyphVertex(7.8, 12.2),
      GlyphVertex(10.7, 15.1),
      GlyphVertex(16.5, 8.8),
    ], role: GlyphRole.line),
  ]);
}
