# FR-0185: Portable modules carried conflicting native Skia libraries
- **Status:** fixed · **Severity:** p1 · **Area:** module/packaging · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** gate: rook/scripts/check-module-provenance.sh
- **Source:** `rook/scripts/publish-modules.sh`; `rook/src/Re.Modules/LauncherModuleLoader.cs`
- **Symptom:** A portable bundle passed packaging but failed module admission: different Windows architectures supplied different bytes for `libSkiaSharp.dll` under the same name.
- **Cause:** Provenance stripped host-owned native libraries only at the package root. Portable publishes put them under `runtimes/<rid>/native`, which the loader also traverses.
- **Resolution:** Strip the host's native libraries in both layouts before signing. Keep unrelated private dependencies intact.
- **Prevention:** The provenance gate refuses residual runtime-specific Skia libraries after stripping. A portable package can be loaded by a launcher generation without relaxing the assembly collision rule.
