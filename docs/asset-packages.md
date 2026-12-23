# Data-only asset packages

Status: current · Owner: rook · Read next: [packaging.md](packaging.md)

Rook installs themes, locales and diagnostics rule packs as signed-registry packages without loading
code. The archive payload is JSON; every executable file is refused before the package is visible.

## Archive layout

```text
assets.json
theme.json        # kind=theme   (or locale.json # kind=locale, or rules.json # kind=diagnostics)
```

`assets.json` is strict: unknown fields, unknown kind, non-semantic version or missing entry are refused.

```json
{ "schemaVersion": 1, "id": "theme.night", "version": "1.0.0",
  "kind": "theme", "displayName": "Night", "entry": "theme.json" }
```

Theme entry uses only known color tokens; omitted tokens keep built-ins, unknown tokens are refused.

```json
{ "colors": { "primary": "#7CE7A0", "surface": "#090C0A" }, "fontFamily": "Noto Sans" }
```

Locale entry has one BCP-47 locale and shared-control labels (`back`, `cancel`, `close`, `search`, …);
missing keys keep built-in English.

```json
{ "locale": "de-DE", "strings": { "back": "Zurück", "cancel": "Abbrechen" } }
```

## Diagnostics rule packs

Strict data-only JSON evaluated over declared log sources; never code — no regex, scripts,
expressions, paths, commands, URLs or network calls. Entry is a single `.json` beside `assets.json`;
no other files, directories or links; entry ≤256 KiB.

```json
{
  "schemaVersion": 1, "kind": "diagnostics-rule-pack", "id": "library.diagnostics",
  "version": "1.0.0", "displayName": "Library log rules", "namespace": "library",
  "gameIds": ["eco:example"], "redact": ["optional-literal"],
  "rules": [{
    "id": "log.boom", "severity": "error", "title": "Example failure",
    "detail": "A literal line sequence was found in a declared log.", "confidence": 0.9,
    "filters": { "loaders": ["fabric"], "sides": ["client"], "os": ["linux"], "arch": ["x64"],
                 "gameVersions": ["1.20.*"], "sourceKinds": ["session-log"], "levels": ["error", "fatal"] },
    "match": [{ "all": [{ "literal": "BOOM", "ignoreCase": true }] }],
    "next": { "kind": "view-source", "sourceKind": "session-log" }
  }]
}
```

Schema is closed: unknown fields, duplicate keys, comments, trailing commas, non-finite numbers and
control characters refused. Limits: 64 rules/pack, 8 clauses/rule, 4 literal atoms/clause, 64 chars
per literal, 8 game ids, 32 redaction literals, 256 KiB/document. Rules match literal atoms only in
non-decreasing line order within one source; one finding with at most three redacted evidence lines.
Filters are ANDed and fail closed without matching loader/side/game-version facts. Namespace must
match the id prefix and an enrolled revocation namespace. `next` is a closed host action, never a
command string. Diagnostics packs are always active, filtered by `gameIds`, rules and host facts; they
ignore `rl asset current` and `rl asset apply` refuses them.

## Install and apply

```bash
rl asset install ./night-theme.zip --sha256 <64-hex>
rl asset list
rl asset apply theme.night
rl asset current
rl asset remove theme.night
```

Whole-archive SHA-256 is mandatory. Archives containing `.dll`, `.exe`, `.so`, `.dylib`, `.js`,
`.mjs`, `.cjs`, `.wasm`, `.bat`, `.cmd` or `.ps1` are refused. Packages live under product data
beside `user-modules/`; current selection is a pointer file for themes/locales only, not a rewritten
payload. A receipt at `<asset-root>/.receipts/<id>.json` records archive SHA-256, origin (`local` or
`registry`) and declared entry.

A signed registry may offer `"kind": "assets"`; `rl module registry install <id>` routes it to the
asset installer and still verifies registry signature and package digest. Installed manifest id and
version must equal the signed registry entry. Signed-registry asset install requires verified
revocation evidence and refuses revoked packages; the catalog excludes revoked packs and
signed-registry-origin packs when verified revocation evidence is unavailable.

A local archive (`rl asset install <archive> --sha256 <64-hex>`) is marked `origin=local` and
user-pinned; it cannot shadow an installed signed-registry package with the same id
(`asset.collision`). Rule code collisions resolve by precedence (signed registry before local), then
pack id/version; lower-precedence rules are skipped and reported.

## Client

The in-tree Avalonia client does not consume asset packages yet. Future integration reads
`rl asset current` on startup and maps theme tokens and locale labels into its own theme/localization;
launcher screen copy stays built-in English. Asset commands and validation are platform behavior.
