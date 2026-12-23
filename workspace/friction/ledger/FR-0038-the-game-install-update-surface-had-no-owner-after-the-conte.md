# FR-0038: The game-install update surface had no owner after the content rename
- **Status:** fixed · **Severity:** p1 · **Area:** contracts · **Found:** 2026-12-11 · **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Application.Tests/GameUpdates/GameUpdateWorkflowTests.cs
- **Source:** `rook/src/Re.Module.Contracts/Product/GameUpdateContracts.cs`
- **Symptom:** Every game surface read as healthy while the platform could not answer "is this game install the version its server wants". `rl content update` updated mods.
- **Cause:** Wave 2 renamed `IGameUpdate` to `IContentUpdate` because the capability only ever touched mods and packs. That rename was correct and it closed the lie, but it was treated as complete…
- **Resolution:** `GameUpdateContracts.cs` carries `IGameUpdate`, `IGameVerify`, `IGameUpdateGate` and eleven stable error codes. `GameUpdateWorkflow` discovers them from the same `IGameStatus` contribution, owns consent and refuses an adapter failure as a launch warning rather than a failed…
- **Prevention:** A capability name that stops describing its object is not finished by the rename alone: the freed name is either retired deliberately or filled with the surface it described.
