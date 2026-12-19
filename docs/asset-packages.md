# Data-only asset packages

Status: current · Owner: rook · Read next: [packaging.md](packaging.md)

Rook can install a theme, a locale or a diagnostics rule pack as a signed-registry package without
loading code. The package is a normal archive, but its payload is JSON and the launcher refuses
every executable file before the package becomes visible.

## Archive layout

```text
assets.json
theme.json        # kind=theme
# or
locale.json       # kind=locale
# or
rules.json        # kind=diagnostics (only assets.json + this one entry)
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

## Diagnostics rule packs

A diagnostics pack is strict, data-only JSON that the host evaluates over the log sources a game
declares. It is never code: there are no regular expressions, scripts, expressions, file paths,
commands, URLs or network calls. The entry must be a single `.json` file beside `assets.json`; the
archive may contain no other files, directories or links, and the entry may not exceed 256 KiB.

```json
{
  "schemaVersion": 1,
  "kind": "diagnostics-rule-pack",
  "id": "library.diagnostics",
  "version": "1.0.0",
  "displayName": "Library log rules",
  "namespace": "library",
  "gameIds": ["eco:example"],
  "redact": ["optional-literal"],
  "rules": [
    {
      "id": "log.boom",
      "severity": "error",
      "title": "Example failure",
      "detail": "A literal line sequence was found in a declared log.",
      "confidence": 0.9,
      "filters": {
        "loaders": ["fabric"],
        "sides": ["client"],
        "os": ["linux"],
        "arch": ["x64"],
        "gameVersions": ["1.20.*"],
        "sourceKinds": ["session-log"],
        "levels": ["error", "fatal"]
      },
      "match": [
        { "all": [{ "literal": "BOOM", "ignoreCase": true }] }
      ],
      "next": { "kind": "view-source", "sourceKind": "session-log" }
    }
  ]
}
```

The schema is closed: unknown fields, duplicate keys, comments, trailing commas, non-finite numbers
and control characters are refused. Limits are 64 rules per pack, 8 clauses per rule, 4 literal
atoms per clause, 64 characters per literal, 8 game ids, 32 redaction literals and 256 KiB per
document. A rule matches literal atoms only, in non-decreasing line order within one declared
source; one rule emits at most one finding with at most three redacted evidence lines. Filters are
ANDed and fail closed when the host has no matching loader, side or game-version fact. The namespace
must match the id prefix and an enrolled revocation namespace. `next` is a closed host action, never
a command string.

Diagnostics packs are always active and filtered by `gameIds`, rules and host facts. They do not use
`rl asset current`; `rl asset apply` refuses a diagnostics pack.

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
product data root beside `user-modules/`; the current selection is a pointer file for themes and
locales only, not a rewritten payload.

The installer writes a small receipt beside installed packages at `<asset-root>/.receipts/<id>.json`
recording the archive SHA-256, origin (`local` or `registry`) and declared entry. The receipt is
outside the package payload.

A signed registry may offer `"kind": "assets"`; `rl module registry install <id>` routes such an
offer to the asset installer and still verifies the registry signature and package digest. The
installed manifest `id` and `version` must equal the signed registry entry. Installing a signed
registry asset requires verified revocation evidence and refuses a revoked package; the pack
catalog also excludes revoked packs and signed-registry-origin packs when verified revocation
evidence is unavailable.

A local archive installed through the explicit `rl asset install <archive> --sha256 <64-hex>` path
is marked `origin=local` and is explicitly pinned by the user. It cannot shadow an installed
signed-registry package with the same id (`asset.collision`). Across packs, rule code collisions
resolve deterministically by precedence (signed registry before local), then pack id/version; the
conflicting lower-precedence rule is skipped and reported.

## Client

The in-tree Avalonia desktop client under `apps/desktop/` does not consume asset packages yet. A
future client integration will read `rl asset current` on startup and map the applied theme tokens
and shared-control locale labels into its own theme and localization layer; the launcher's own
screen copy remains the built-in text. The asset commands and package validation remain platform
behavior.
