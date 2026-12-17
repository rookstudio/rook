# FR-0091: Module payloads never enter the generated desktop schema

- **Status:** fixed
- **Severity:** p2
- **Area:** game/minecraft
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** check: rook/scripts/check-architecture.sh
- **Guard:** gate: rook/gate.sh
- **Source:** `rook-games/games/minecraft/modules/Re.Module.Minecraft/ComponentCommands.cs`

## Symptom

Minecraft command declarations already name typed module payloads (`MinecraftComponentListView`,
`MinecraftContentPackListView`, `MinecraftDefaultsView`, instance and snapshot views). They render in
the terminal, but the generated desktop schema and models never contain those roots, so a desktop
surface can only show them through a raw label fallback. The same holds for every installed game
module's payload types.

## Cause

The legacy payload generator discovers payload roots from the composition root's compiled command
declarations. An installed module is loaded later from its own assembly and manifest, so its
`[Payload(typeof(...))]` records are outside the generator's input. Nothing validated that an
installed module's typed payloads were representable by the generated client.

## Resolution

The generator gained repeatable `--module-dir` paths, validated each module's `module.json` id and
assembly, loaded the module assemblies beside the launcher assemblies, and derived the payload union
from every `[Payload]` declaration across both. The legacy payload check built every sibling
official module under `rook-modules` and `rook-games`, passed each module output directory to the
generator, and compared the generated schema and models with the regenerated union. The legacy
desktop shell, generator, schema and check were removed in the desktop cutover; typed module
payloads still travel through the command catalog and typed daemon contract.

## Prevention

`rook/gate.sh` still runs the command and payload tests, and `rook/scripts/check-architecture.sh`
refuses the removed generator, generated schema, payload check and legacy desktop shell from
returning. New official modules expose typed payloads through their manifests and declarations, not
a hand-maintained root list.
