# FR-0023: The base launcher had to know every game
- **Status:** fixed · **Severity:** p1 · **Area:** launcher/architecture · **Found:** 2026-11-28 · **Fixed:** 2026-11-28
- **Guard:** check: rook/workspace/check-state.sh
- **Commit:** rook@57a6d888
- **Source:** game-free split, 2026-11-28; `reports/platform-generations.md`
- **Symptom:** The launcher tree carried the game modules, so shipping or changing a game meant editing the base. Game names and game branches leaked into shared composition, and a new game required a launcher release rather than a package.
- **Cause:** The base and the games were one repository and one composition.
- **Resolution:** The base launcher is game-free: no game name, package, adapter or branch in shared code. Official games live in `rook-games/games/<id>` and become available by installing a module from the registry or a local package.
- **Prevention:** `check-state.sh` fails when a game name appears in the launcher or `rook-core` source, manifests or project files, so the boundary is a conductor check rather than a convention.
