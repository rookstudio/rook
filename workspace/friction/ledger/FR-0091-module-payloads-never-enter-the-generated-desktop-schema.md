# FR-0091: Module payloads never enter the generated desktop schema
- **Status:** fixed · **Severity:** p2 · **Area:** game/minecraft · **Found:** 2026-12-13 · **Fixed:** 2026-12-14
- **Guard:** check: rook/scripts/check-architecture.sh
- **Guard:** gate: rook/gate.sh
- **Source:** `rook-games/games/minecraft/modules/Re.Module.Minecraft/ComponentCommands.cs`
- **Symptom:** Minecraft command declarations already name typed module payloads (`MinecraftComponentListView`, `MinecraftContentPackListView`, `MinecraftDefaultsView`, instance and snapshot views).
- **Cause:** The legacy payload generator discovers payload roots from the composition root's compiled command declarations. An installed module is loaded later from its own assembly and manifest…
- **Resolution:** The generator gained repeatable `--module-dir` paths, validated each module's `module.json` id and assembly, loaded the module assemblies beside the launcher assemblies, and derived the payload union from every `[Payload]` declaration across both.
- **Prevention:** `rook/gate.sh` still runs the command and payload tests, and `rook/scripts/check-architecture.sh` refuses the removed generator, generated schema, payload check and legacy desktop shell from returning.
