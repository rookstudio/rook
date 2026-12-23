# FR-0037: The default SS14 engine host wrote its content registration through a read-only connection
- **Status:** fixed · **Severity:** p0 · **Area:** game/ss14 · **Found:** 2026-12-10 · **Fixed:** 2026-12-10
- **Guard:** test: rook-games/games/ss14/tests/Re.Eco.SS14.Tests/SS14ClientFilesTests.cs
- **Source:** `rook-games/games/ss14/src/Re.Eco.SS14/SS14ClientFiles.cs`
- **Symptom:** `rl ss14 play --allow-launch` returned exit code 1 with `attempt to write a readonly database` and the Robust engine never loaded. Every other SS14 surface — hub, accounts, engine and content resolution, content verify, sessions…
- **Cause:** `ContentDbFileApi` is documented as a read-only `IFileApi` and opens every pooled connection with `SqliteOpenMode.ReadOnly`. Its constructor also called `AddRunningClient`, which runs `INSERT OR REPLACE INTO RunningClient`…
- **Resolution:** `ContentDbFileApi` now takes an explicit `SqliteOpenMode`. `RegisterRunningClient` and `Dispose` each open one `ReadWrite` connection for the single bookkeeping statement; the manifest load and every `TryOpen` use `ReadOnly` connections.
- **Prevention:** A capability that both reads and mutates has one test that constructs it over a real temporary database and asserts the visible row — not just the byte reads.
