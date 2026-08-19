using Xunit;

// The renderer tests capture the process-wide console (Console.Out/AnsiConsole.Console); the
// assembly runs serially so captures do not race other classes.
[assembly: CollectionBehavior(DisableTestParallelization = true)]