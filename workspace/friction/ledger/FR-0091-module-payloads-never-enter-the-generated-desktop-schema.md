# FR-0091: Module payloads never enter the generated desktop schema

- **Status:** fixed
- **Severity:** p2
- **Area:** game/minecraft
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** check: rook/scripts/check-gui-payloads.sh
- **Guard:** test: rook/apps/desktop/test/payload_contract_test.dart
- **Guard:** gate: rook/gate.sh
- **Source:** `rook/tools/Re.PayloadGen`; `rook/protocol/payload-schemas.json`; `rook-games/games/minecraft/modules/Re.Module.Minecraft/ComponentCommands.cs`

## Symptom

Minecraft command declarations already name typed module payloads (`MinecraftComponentListView`,
`MinecraftContentPackListView`, `MinecraftDefaultsView`, instance and snapshot views). They render in
the terminal, but the generated desktop schema and Dart models never contain those roots, so a
desktop surface can only show them through a raw label fallback. The same holds for every installed
game module's payload types.

## Cause

`Re.PayloadGen` discovers payload roots from the composition root's compiled command declarations.
An installed module is loaded later from its own assembly and manifest, so its `[Payload(typeof(...))]`
records are outside the generator's input. Nothing validates that an installed module's typed
payloads are representable by the generated client.

## Resolution

`Re.PayloadGen` now accepts repeatable `--module-dir` paths, validates each module's `module.json`
id and assembly (refusing duplicates and missing assemblies), loads the module assemblies beside the
launcher assemblies, and derives the payload union from every `[Payload]` declaration across both.
`rook/scripts/check-gui-payloads.sh` builds every sibling official module under `rook-modules` and
`rook-games`, passes each module output directory to the generator, and fails when
`protocol/payload-schemas.json` or `apps/desktop/lib/src/domain/payloads.g.dart` differs from the
regenerated union. The committed schema and Dart models now contain the Minecraft module payload
roots (component, pack, defaults, server and world views) and the other official module payloads.

## Prevention

`check-gui-payloads.sh` runs in `rook/gate.sh`, and both the generator and script reject duplicate
module ids/assemblies and duplicate payload names before comparing the generated artifacts.
`payload_contract_test.dart` decodes an official module payload from the generated union and
asserts that an unknown module payload remains raw. New official modules are picked up through
their manifests, not a hand-maintained root list.
