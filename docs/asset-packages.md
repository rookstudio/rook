# Data-only asset packages

Status: current · Owner: rook · Read next: [packaging.md](packaging.md)

Rook can install a theme or a locale as a signed-registry package without loading code. The package
is a normal archive, but its payload is JSON and the launcher refuses every executable file before
the package becomes visible.

## Archive layout

```text
assets.json
theme.json        # kind=theme
# or
locale.json       # kind=locale
```

`assets.json` is strict: unknown fields, an unknown kind, a non-semantic version or a missing entry
are refused.

```json
{
  "schemaVersion": 1,
  "id": "theme.night",
  "version": "1.0.0",
  "kind": "theme",
  "displayName": "Night",
  "entry": "theme.json"
}
```

A theme entry contains only the color tokens the desktop understands. Omitted tokens keep the
built-in scheme; an unknown token is refused rather than silently ignored.

```json
{
  "colors": {
    "primary": "#7CE7A0",
    "surface": "#090C0A"
  },
  "fontFamily": "Noto Sans"
}
```

A locale entry contains one BCP-47 locale and shared-control labels. The desktop applies the labels
it knows (`back`, `cancel`, `close`, `search`, …); missing keys keep the built-in English text.

```json
{
  "locale": "de-DE",
  "strings": {
    "back": "Zurück",
    "cancel": "Abbrechen"
  }
}
```

## Install and apply

```bash
rl asset install ./night-theme.zip --sha256 <64-hex>
rl asset list
rl asset apply theme.night
rl asset current
rl asset remove theme.night
```

The whole-archive SHA-256 is mandatory. Archives containing `.dll`, `.exe`, `.so`, `.dylib`,
`.js`, `.mjs`, `.cjs`, `.wasm`, `.bat`, `.cmd` or `.ps1` files are refused. Packages live under the
product data root beside `user-modules/`; the current selection is a pointer file, not a rewritten
payload.

A signed registry may offer `"kind": "assets"`; `rl module registry install <id>` routes such an
offer to the asset installer and still verifies the registry signature and package digest.

## Desktop

The shell reads `rl asset current` on startup and rebuilds its `ThemeData` from the applied theme
tokens. A locale package changes the shared Prism control labels through the same delegate; the
launcher's own screen copy remains the built-in text. The Settings page lists installed packages
and applies one without restarting.
