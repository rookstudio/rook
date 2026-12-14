# FR-0111: A managed game runs as dotnet tModLoader.dll but the process seam matches only a name

- **Status:** fixed
- **Severity:** p1
- **Area:** sdk/process
- **Found:** 2026-12-13
- **Fixed:** 2026-12-14
- **Guard:** test: rook/tests/Re.GameKit.Tests/ProcessProbeTests.cs
- **Guard:** test: rook/tests/Re.Platform.Local.Tests/PlatformServicesTests.cs
- **Guard:** test: rook-games/games/terraria/tests/Re.Eco.Terraria.Tests/TerrariaGameTests.cs
- **Guard:** gate: rook/gate.sh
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

## Resolution

Resolved. `ProcessQuerySpec`/`ProcessCommandLineMatch` now let a game provide a bounded executable
or command-line matcher; `ProcessProbe` and `TerrariaProcess` recognize `dotnet tModLoader.dll` on
Linux while keeping the legacy name-only fallback for implementations that do not support command
lines.

## Prevention

`ModuleSignatureVersionTests` locks the new contract surface and `TerrariaGameTests` covers the
managed `dotnet tModLoader.dll` process running check; `rook/gate.sh` runs both.
