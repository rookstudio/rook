using Xunit;

// The CLI tests capture the process-wide console (Console.Out/AnsiConsole.Console) around each
// run; parallel collections would race on that global state, so the assembly runs serially.
[assembly: CollectionBehavior(DisableTestParallelization = true)]