# FR-0111: A managed game runs as dotnet tModLoader.dll but the process seam matches only a name

- **Status:** open
- **Severity:** p1
- **Area:** sdk/process
- **Found:** 2026-12-13
- **Source:** `rook/src/Re.GameKit/ProcessProbe.cs`; `rook/src/Re.Module.Contracts/Platform/PlatformContracts.cs`; `rook-games/games/terraria/src/Re.Eco.Terraria/TerrariaProcess.cs`

## Symptom

tModLoader is started by Steam as `dotnet tModLoader.dll`, so its process name is `dotnet`, not
`tModLoader`. A name-only probe reports the game as not running while it owns `enabled.json`,
which lets a mod edit, a world/player delete or a save restore race the live session. The same
shape applies to every Java and .NET game the launcher hands to an external runtime.

## Cause

`IProcessQuery`/`ProcessProbe` expose a process name and nothing else. The platform cannot see a
process's executable path, main module or command line, so a game that is a runtime plus an
assembly has no way to be identified without a game-local parallel process API.

## Next

Extend the process seam with an executable/main-module or command-line matcher (or let a game
register a matcher the platform evaluates), and cover the Terraria `dotnet tModLoader.dll` case in a
test. Until then the Terraria module resolves the archive/enabled state but cannot honestly refuse a
write while that process is visible.
