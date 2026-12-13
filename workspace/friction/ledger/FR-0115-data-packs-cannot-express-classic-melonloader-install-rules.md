# FR-0115: Data packs cannot express classic MelonLoader install rules or another loader family

- **Status:** open
- **Severity:** p2
- **Area:** module/content
- **Found:** 2026-12-13
- **Source:** `rook-modules/modules/Re.Module.Recipes/GamePack.cs`; `rook-modules/modules/Re.Module.Recipes/catalog/thunderstore.json`

## Symptom

The generated catalog lists 412 Thunderstore games, but 96 have no pack. Classic MelonLoader games
are marked `install-rules`, and Northstar/Shimloader/other loader families are marked `loader`.
They cannot be turned into packs by adding data, even though the runtime already installs
recursive MelonLoader and BepInEx packages, so a whole catalog tier stays status-only.

## Cause

The pack schema selects fixed compiled primitives and forbids install-rule data or paths. Classic
MelonLoader needs per-community placement rules, and another loader family needs its own archive
layout and allowlist; both are compiled family behavior, not pack fields. A data pack can only pick
an existing primitive, so adding these games requires runtime code and a reviewed loader mapping.

## Next

Add compiled loader-family primitives for classic MelonLoader and the named families, with exact
allowlists, digests and staged commits, then regenerate the affected packs. Keep the catalog
reasons until the primitive exists; do not widen the pack schema into an install-rule language.
