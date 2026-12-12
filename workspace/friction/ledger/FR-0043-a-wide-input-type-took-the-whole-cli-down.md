# FR-0043: a wide input type took the whole CLI down

- **Status:** fixed
- **Severity:** p1
- **Area:** tooling
- **Found:** 2026-12-11
- **Fixed:** 2026-12-11
- **Guard:** test: rook/tests/Re.Cli.Tests/CommandInputWireTypeTests.cs
- **Source:** `src/Re.Cli.App/ContentDownloadProductPlugin.cs`

## Symptom

Adding `--size` as an `Int64` to the download enqueue command made every `rl` command fail at
startup with `command input property 'Size' has unsupported type Int64`. The command itself was
never reached: Respect builds one catalog, so one unbindable property took the whole surface down.

## Cause

The input record used a CLR `long` because the queue's byte counts are `long`. Respect's command
binding supports `string`, `bool`, `int`, `Guid`, enums and domain ids; a wider numeric type is a
catalog-construction error, not a per-command refusal. No test built the full catalog or inspected
the declared input types, so the build stayed green.

## Next

Keep wire-facing command inputs to bindable primitives and convert to `long` inside the handler.
Scan every declared command input for unsupported numeric and date types, so the failure is caught
by reflection before a process starts.

## Resolution

`ContentDownloadEnqueueInput.Size` is an `int` and the handler widens it to the queue's nullable
`long` expected size. `CommandInputWireTypeTests` loads the command-bearing assemblies, finds each
`ICommand<TInput, TResult>` input, and fails when a property uses `long`, `ulong`, `short`, `ushort`,
`byte`, `sbyte`, `float`, `double`, `decimal`, `DateTime`, `DateTimeOffset` or `TimeSpan`.

## Prevention

The test runs in the normal CLI test assembly and names the input type and property in its failure;
a future numeric option cannot silently break catalog construction for every command.
