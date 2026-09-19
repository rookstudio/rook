using Xunit;

// Acceptance harnesses replace the process-wide Spectre console while a command runs.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
