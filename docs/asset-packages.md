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

A theme entry contains only the color tokens a client understands. Omitted tokens keep the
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

A locale entry contains one BCP-47 locale and shared-control labels. A client applies the labels it
knows (`back`, `cancel`, `close`, `search`, …); missing keys keep the built-in English text.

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

## Client

The in-tree Avalonia desktop client under `apps/desktop/` does not consume asset packages yet. A
future client integration will read `rl asset current` on startup and map the applied theme tokens
and shared-control locale labels into its own theme and localization layer; the launcher's own
screen copy remains the built-in text. The asset commands and package validation remain platform
behavior.
