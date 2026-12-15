# FR-0159: Share adapters lacked truthful manifests and config selection

- **Status:** fixed
- **Severity:** p1
- **Area:** game/sharing
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook-games/games/rimworld/tests/Re.Module.RimWorld.Tests/RimWorldShareTests.cs
- **Guard:** test: rook-games/games/terraria/tests/Re.Module.Terraria.Tests/TerrariaModuleTests.cs
- **Guard:** test: rook-modules/tests/Re.Module.Recipes.Tests/RecipeShareTests.cs
- **Guard:** test: rook-games/games/ss14/tests/Re.Eco.SS14.Tests/SS14ShareTests.cs
- **Guard:** gate: rook-games/gate.sh
- **Guard:** gate: rook-modules/gate.sh
- **Source:** `rook-games/games/rimworld/modules/Re.Module.RimWorld/RimWorldShareGame.cs`

## Symptom

RimWorld and Terraria emitted normalized references but no content manifest or preview file rows,
so `--only`/`--skip` could not select their mods and the desktop showed no per-file review. Recipes
omitted config attachments from the manifest, making config selection unreachable, and adapters
matched include/exclude ids case-sensitively even though the core expects case-insensitive ids.
SS14 `--replace` dropped the local official hubs and could assign duplicate or unstable hub ids.

## Cause

The schema-2 manifest was added to the platform and only partially adopted by adapters; selection
was applied via raw payload matching rather than a manifest-backed, case-insensitive table. SS14
persistence filtered all official hubs before saving and derived ids from names without reserving
the official id or resolving collisions.

## Resolution

RimWorld and Terraria capture exact optional manifests and emit preview file rows; Recipes includes
config attachments as override entries with hashed preview rows; all three filter payloads and
manifests case-insensitively using the declared selection. SS14 preserves local official hubs on
replace and assigns deterministic collision-safe ids while reserving `official`.

## Prevention

Adapter suites assert captured manifests, preview rows, case-insensitive selection reaching
apply/preview, legacy manifest-less records and SS14 official-hub preservation/id determinism.
Both repository gates run these suites.
