# FR-0043: a wide input type took the whole CLI down
- **Status:** fixed · **Severity:** p1 · **Area:** tooling · **Found:** 2026-12-11 · **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Cli.Tests/CommandInputWireTypeTests.cs
- **Source:** `src/Re.Cli.App/ContentDownloadProductPlugin.cs`
- **Symptom:** Adding `--size` as an `Int64` to the download enqueue command made every `rl` command fail at startup with `command input property 'Size' has unsupported type Int64`.
- **Cause:** The input record used a CLR `long` because the queue's byte counts are `long`. Respect's command binding supports `string`, `bool`, `int`, `Guid`, enums and domain ids…
- **Resolution:** `ContentDownloadEnqueueInput.Size` is an `int` and the handler widens it to the queue's nullable `long` expected size. `CommandInputWireTypeTests` loads the command-bearing assemblies, finds each `ICommand<TInput, TResult>` input, and fails when a property uses `long`…
- **Prevention:** The test runs in the normal CLI test assembly and names the input type and property in its failure; a future numeric option cannot silently break catalog construction for every command.
