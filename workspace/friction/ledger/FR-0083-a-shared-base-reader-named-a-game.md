# FR-0083: A shared base reader named a game

- **Status:** fixed
- **Severity:** p1
- **Area:** launcher/architecture
- **Found:** 2026-12-12
- **Fixed:** 2026-12-12
- **Guard:** check: rook/workspace/check-state.sh
- **Commit:** rook@5eacb45
- **Source:** `rook/src/Re.GameKit/ModManifest.cs`

## Symptom

The workspace game-free check rejected a change to `Re.GameKit`: the shared manifest reader's
summary said it read the `Hytale-shaped` JSON. The code was generic, but the base package's public
documentation named a game.

## Cause

The reader was extracted while Hytale was the first consumer. Its comment described where the
format came from instead of the contract the type offers. The implementation accepted
group/name/version/dependency fields and had no Hytale dependency, so tests and compilation stayed
green; only the architecture boundary caught the leak.

## Resolution

The comment now describes a JSON `manifest.json` with the common group/name/version/dependency
shape and leaves game-specific formats to each game. The reader remains a concrete parser, not a
universal manifest format. Commit `5eacb45` also keeps malformed JSON returning `null`.

## Prevention

`rook/workspace/check-state.sh` runs the game-free base check in `verify.sh` and the workspace CI
job. It scans the base repositories for game names. A future shared type that documents one
concrete game fails before it ships, even when its behavior stays generic.
