using Respect.CommandLine;

if (args.Length != 1)
{
    Console.Error.WriteLine("usage: PassiveSentinelSnapshotWriter <snapshot-path>");
    return 2;
}

var snapshotPath = Path.GetFullPath(args[0]);
var directory = Path.GetDirectoryName(snapshotPath);
if (!string.IsNullOrWhiteSpace(directory))
    Directory.CreateDirectory(directory);

var registry = new CommandRegistry();
registry.Register(new CommandContribution
{
    SourceId = "passive-sentinel-fixture",
    Descriptor = CommandBuilder.Create("fixture.echo", "echo")
        .Summary("Echo a fixture line.")
        .Build(),
});

var application = new CommandLineApplication(registry, new ApplicationOptions
{
    Name = "rl",
    Version = "fixture",
    StandardOutput = TextWriter.Null,
    StandardError = TextWriter.Null,
    HandleConsoleCancellation = false,
}).AddCompletion();

CompletionSnapshotInputs? inputs = null;
if (!await CompletionSnapshot.TryWriteAsync(
        application, snapshotPath, inputs, CancellationToken.None).ConfigureAwait(false))
{
    Console.Error.WriteLine("snapshot writer: failed to write the fixture snapshot");
    return 1;
}

return 0;
