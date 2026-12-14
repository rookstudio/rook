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
    var plan = await engine.PlanAsync("instance", desired, ContentDeploymentMethods.Copy);
    await engine.ApplyAsync("instance", desired, new ContentDeploymentRequest(
        "instance",
        Confirmed: true,
        Method: ContentDeploymentMethods.Copy,
        ExpectedPlanHash: plan.PlanHash));
    var target = Path.Combine(game, "file-0.bin");
    File.WriteAllText(target, "user edit");
}

if (options.Scenario is "purge" or "purge-restored-backup")
{
    var plan = await engine.PlanAsync("instance", desired, ContentDeploymentMethods.Copy);
    await engine.ApplyAsync("instance", desired, new ContentDeploymentRequest(
        "instance",
        Confirmed: true,
        Method: ContentDeploymentMethods.Copy,
        ExpectedPlanHash: plan.PlanHash));
}

if (options.Scenario == "purge-restored-backup")
{
    // A user edit becomes a recorded backup when the next desired set replaces it. Purge then
    // both removes the owned replacement and restores that backup to the same path.
    var target = Path.Combine(game, "file-0.bin");
    File.WriteAllText(target, "user edit");
    var replacement = Path.Combine(cache, "file-0-v2.bin");
    File.WriteAllText(replacement, "v2-0");
    var replacementDesired = new ContentDeploymentFile(
        "entry-0",
        new ContentFileTarget("game", "file-0.bin"),
        replacement,
        AtomicFile.Sha256File(replacement),
        new FileInfo(replacement).Length);
    var plan = await engine.PlanAsync(
        "instance", [replacementDesired], ContentDeploymentMethods.Copy);
    await engine.ApplyAsync(
        "instance",
        [replacementDesired],
        new ContentDeploymentRequest(
            "instance",
            Confirmed: true,
            Method: ContentDeploymentMethods.Copy,
            ExpectedPlanHash: plan.PlanHash));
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

if (options.Scenario.StartsWith("purge", StringComparison.Ordinal))
{
    await engine.PurgeAsync(
        "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));
}
else
{
    var plan = await engine.PlanAsync("instance", desired, ContentDeploymentMethods.Copy);
    await engine.ApplyAsync("instance", desired, new ContentDeploymentRequest(
        "instance",
        Confirmed: true,
        Method: ContentDeploymentMethods.Copy,
        ExpectedPlanHash: plan.PlanHash));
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
