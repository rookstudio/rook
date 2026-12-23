# FR-0186: Local module builds disagreed on a shared compression dependency
- **Status:** fixed · **Severity:** p1 · **Area:** module/packaging · **Found:** 2026-12-22 · **Fixed:** 2026-12-22
- **Guard:** gate: rook/workspace/check-dev-modules.sh
- **Source:** `rook-games/games/drg/src/Re.Eco.Drg/Re.Eco.Drg.csproj`; `rook/workspace/dev.sh`
- **Symptom:** Individual game packages built successfully, but starting the daemon with all local modules removed SS14 from the available games.
- **Cause:** DRG resolved the transitive `ZstdSharp.Port` minimum from UAssetAPI. SS14 used a newer central version. The in-process loader refuses conflicting copies of `ZstdSharp.dll`.
- **Resolution:** Reference the central package directly from the DRG project shared by the game and its extensions. Keep the loader's collision check intact.
- **Prevention:** `./dev.sh --check` compares the staged IDs and versions to the daemon's active generation and fails on missing packages or audit errors. The normal desktop launch runs the same check before opening the window.
