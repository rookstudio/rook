# FR-0091: Module payloads never enter the generated desktop schema

- **Status:** open
- **Severity:** p2
- **Area:** game/minecraft
- **Found:** 2026-12-13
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

## Next

Teach `Re.PayloadGen` to read installed module manifests and their assemblies, regenerate
`payload-schemas.json` and the Dart models from that union, and add a module-payload conformance
check to `rook/scripts/check-gui-payloads.sh`. Generated files stay build output; do not hand-edit
them.
