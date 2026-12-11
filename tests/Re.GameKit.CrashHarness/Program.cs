using Re.GameKit;
using Re.Product;

// A real process that blocks at one named deployment boundary so the parent can SIGKILL it.
var options = Options.Parse(args);
var game = Path.Combine(options.Root, "game");
var state = Path.Combine(options.Root, "state");
var cache = Path.Combine(options.Root, "cache");
Directory.CreateDirectory(game);
Directory.CreateDirectory(cache);
var engine = new ContentDeploymentEngine(
    state,
    new ContentDeploymentLayout(
        [new ContentRoot("game", game)],
        [],
        DefaultMethod: ContentDeploymentMethods.Copy));
var desired = new List<ContentDeploymentFile>();
for (var index = 0; index < options.Ops; index++)
{
    var name = $"file-{index}.bin";
    var source = Path.Combine(cache, name);
    File.WriteAllText(source, "v1-" + index);
    desired.Add(new ContentDeploymentFile(
        "entry-" + index,
        new ContentFileTarget("game", name),
        source,
        AtomicFile.Sha256File(source),
        new FileInfo(source).Length));
}

if (options.Scenario == "same-revision")
{
    await engine.ApplyAsync("instance", desired, new ContentDeploymentRequest(
        "instance", Confirmed: true, Method: ContentDeploymentMethods.Copy));
    var target = Path.Combine(game, "file-0.bin");
    File.WriteAllText(target, "user edit");
}

if (options.Scenario == "purge")
{
    await engine.ApplyAsync("instance", desired, new ContentDeploymentRequest(
        "instance", Confirmed: true, Method: ContentDeploymentMethods.Copy));
}

ContentDeploymentFaults.Hit = (point, index) =>
{
    if (!string.Equals(point, options.CrashAt, StringComparison.Ordinal)
        || (options.CrashIndex >= 0 && index != options.CrashIndex))
    {
        return;
    }
    File.WriteAllText(options.Ready, $"{point}:{index}");
    Thread.Sleep(Timeout.Infinite);
};

if (options.Scenario == "purge")
{
    await engine.PurgeAsync(
        "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));
}
else
{
    await engine.ApplyAsync("instance", desired, new ContentDeploymentRequest(
        "instance", Confirmed: true, Method: ContentDeploymentMethods.Copy));
}
Console.WriteLine("DONE");
return 0;

internal sealed record Options(
    string Root, int Ops, string Scenario, string CrashAt, int CrashIndex, string Ready)
{
    public static Options Parse(string[] args)
    {
        string? root = null;
        var ops = 1;
        var scenario = "fresh";
        string? crashAt = null;
        var crashIndex = -1;
        string? ready = null;
        for (var index = 0; index < args.Length; index++)
        {
            var value = index + 1 < args.Length ? args[index + 1] : null;
            switch (args[index])
            {
                case "--root": root = value; index++; break;
                case "--ops": ops = int.Parse(value!); index++; break;
                case "--scenario": scenario = value!; index++; break;
                case "--crash-at": crashAt = value; index++; break;
                case "--crash-index": crashIndex = int.Parse(value!); index++; break;
                case "--ready": ready = value; index++; break;
            }
        }
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(crashAt)
            || string.IsNullOrWhiteSpace(ready))
        {
            throw new ArgumentException("root, crash-at and ready are required");
        }
        return new Options(root, ops, scenario, crashAt, crashIndex, ready);
    }
}
