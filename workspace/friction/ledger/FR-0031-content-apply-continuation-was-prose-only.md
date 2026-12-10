# FR-0031: Content apply returned only a prose continuation

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/content
- **Found:** 2026-12-10
- **Fixed:** 2026-12-10
- **Guard:** test: rook/tests/Re.Cli.Tests/ContentCommandTests.cs
- **Guard:** test: rook-games/games/hytale/tests/Re.Eco.Hytale.Tests/Catalog/HytaleContentGameTests.cs
- **Source:** `rook/src/Re.Module.Contracts/Product/ContentContracts.cs`

## Symptom

`ContentApplyResult.Next` was a sentence such as `rl drg mods apply --allow-write`. A GUI could
render it but could not dispatch it, and each game formatted the same shell line independently.
`GameStatus` already had a typed `NextCommand`; content apply had only the legacy string.

## Cause

The typed continuation was added to game status first and was not carried into the content apply
result. The shared shell renderer lived as a private helper in the status projection, so content
code had no neutral way to format the same command.

## Next

Carry `LauncherNextCommand` on the apply result and expose one renderer both surfaces use.

## Resolution

`ContentApplyResult.NextCommand` is the typed continuation; `LauncherNextCommand.ToCommandLine()`
renders it with the `rl` prefix. The legacy `Next` string remains. Hytale, Minecraft, RimWorld,
Terraria and DRG set both fields, and the CLI prefers the typed field when present.

## Prevention

`ContentCommandTests` asserts that the typed continuation, not the legacy string, reaches the
rendered `Next` field. Hytale's apply test asserts the typed and rendered forms agree. A future
apply adapter that omits the typed field still works, but cannot silently change the rendered
command.
