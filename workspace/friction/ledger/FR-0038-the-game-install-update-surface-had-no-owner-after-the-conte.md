# FR-0038: The game-install update surface had no owner after the content rename

- **Status:** fixed
- **Severity:** p1
- **Area:** contracts
- **Found:** 2026-12-11
- **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Application.Tests/GameUpdates/GameUpdateWorkflowTests.cs
- **Source:** `rook/src/Re.Module.Contracts/Product/GameUpdateContracts.cs`

## Symptom

Every game surface read as healthy while the platform could not answer "is this game install the
version its server wants". `rl content update` updated mods. Nothing updated or even compared a
client build. `rl status`, `rl doctor` and every game README described only content updates, so a
game whose server refuses any other version had no desktop or CLI answer, and its launch path had
nothing to refuse on.

## Cause

Wave 2 renamed `IGameUpdate` to `IContentUpdate` because the capability only ever touched mods and
packs. That rename was correct and it closed the lie, but it was treated as complete: the name
`IGameUpdate` was freed and then left unowned instead of being filled with the install-level
capability it had always implied. Nothing failed, because no module implemented the missing surface
and no test can fail against an interface that does not exist.

The gap only surfaced when a game with a hard version rule (Honkai Impact 3rd) was requested: the
content surface cannot express a mandatory install version, and `IContentUpdateGate` deliberately
warns rather than blocks. The two rules - "content may be stale" and "the client must match the
server" - had been collapsed into one contract.

## Next

Give the install its own capability instead of widening the content one: `IGameUpdate` with its own
check/apply, `IGameVerify` for integrity, and `IGameUpdateGate` for the launch path. `Mandatory` is
the game's own rule and the only reason a launch may be blocked; an adapter that cannot perform the
patch names `ExternalCommand` instead of pretending to write.

## Resolution

`GameUpdateContracts.cs` carries `IGameUpdate`, `IGameVerify`, `IGameUpdateGate` and eleven stable
error codes. `GameUpdateWorkflow` discovers them from the same `IGameStatus` contribution, owns
consent and refuses an adapter failure as a launch warning rather than a failed launch.
`GameUpdateWorkflowTests` proves the mandatory update blocks and names the fixing command, an
optional update never blocks, and an unconfirmed apply never reaches the game.
`docs/module-sdk.md` now states the boundary: `IContentUpdate` writes content, `IGameUpdate` writes
the client, and neither may be used for the other.

## Prevention

A capability name that stops describing its object is not finished by the rename alone: the freed
name is either retired deliberately or filled with the surface it described. `docs/module-sdk.md`
now lists `IContentUpdate`, `IContentEdit`, `IGameUpdate` and `IGameVerify` side by side with the
file each may write, and `GameUpdateContracts.cs` refuses to share a record with the content
surface. A new game module that needs a version rule reaches for `IGameUpdate` and gets the launch
gate in the same contract instead of widening content updates.
