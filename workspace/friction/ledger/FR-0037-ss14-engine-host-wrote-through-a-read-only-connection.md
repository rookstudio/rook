# FR-0037: The default SS14 engine host wrote its content registration through a read-only connection

- **Status:** fixed
- **Severity:** p0
- **Area:** game/ss14
- **Found:** 2026-12-10
- **Fixed:** 2026-12-10
- **Guard:** test: rook-games/games/ss14/tests/Re.Eco.SS14.Tests/SS14ClientFilesTests.cs
- **Source:** `rook-games/games/ss14/src/Re.Eco.SS14/SS14ClientFiles.cs`

## Symptom

`rl ss14 play --allow-launch` returned exit code 1 with `attempt to write a readonly database` and
the Robust engine never loaded. Every other SS14 surface — hub, accounts, engine and content
resolution, content verify, sessions — worked, so the module read as healthy.

## Cause

`ContentDbFileApi` is documented as a read-only `IFileApi` and opens every pooled connection with
`SqliteOpenMode.ReadOnly`. Its constructor also called `AddRunningClient`, which runs
`INSERT OR REPLACE INTO RunningClient`, on that same connection. The insert threw
`SqliteException`, `SS14InProcessLoader` turned it into `SS14ClientResult(1, message)`, and the
engine never started. `Dispose` had the mirror-image defect on the same connection, but its
`DELETE` sat inside a `catch (SqliteException)` so the failure was invisible.

No test constructed `ContentDbFileApi`: the module suite covers the store, the hub, auth and launch
arguments, and the loader host is only exercised by an opt-in real-engine path. The readonly-open
and the insert were written in the same change and read as consistent, so review did not separate
"this API reads bytes" from "this API also has to record a consumer".

## Next

Split the read path from the bookkeeping write. Keep the pooled connections read-only, and perform
the `RunningClient` insert and delete on a short-lived `SqliteOpenMode.ReadWrite` connection.

## Resolution

`ContentDbFileApi` now takes an explicit `SqliteOpenMode`. `RegisterRunningClient` and `Dispose`
each open one `ReadWrite` connection for the single bookkeeping statement; the manifest load and
every `TryOpen` use `ReadOnly` connections. `SS14ClientFilesTests` installs real content into a
temporary store, constructs the file API over it, asserts the row exists, reads a file through
`TryOpen`, disposes, and asserts the row is gone.

## Prevention

A capability that both reads and mutates has one test that constructs it over a real temporary
database and asserts the visible row — not just the byte reads. `Dispose` no longer swallows a
`SqliteException` on the only connection it writes through, because that connection is written for
exactly one statement and a failure there is a real failure.
