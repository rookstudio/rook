using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

/// <summary>Shared fixture for deployment tests: one game root, one state directory and a cache of
/// source files outside the roots. Nothing touches the network and every test names its own tree.</summary>
internal sealed class DeploymentFixture : IDisposable
{
    private readonly TempTree _tree = new();
    private int _sources;

    public string Root => _tree.PathOf("game");

    public string State => _tree.PathOf("state");

    public string Cache => _tree.PathOf("cache");

    public ContentDeploymentLayout Layout(
        bool caseInsensitive = false,
        string defaultMethod = ContentDeploymentMethods.Auto) =>
        new(
            [new ContentRoot("game", Root)],
            [],
            caseInsensitive,
            defaultMethod);

    public ContentDeploymentEngine Engine(
        ContentDeploymentLimits? limits = null,
        bool caseInsensitive = false,
        string defaultMethod = ContentDeploymentMethods.Auto) =>
        limits is null
            ? new ContentDeploymentEngine(State, Layout(caseInsensitive, defaultMethod))
            : new ContentDeploymentEngine(State, Layout(caseInsensitive, defaultMethod), limits);

    public string WriteSource(string name, string text)
    {
        Directory.CreateDirectory(Cache);
        var path = Path.Combine(Cache, name);
        File.WriteAllText(path, text);
        return path;
    }

    public string SourcePath(string text)
    {
        Directory.CreateDirectory(Cache);
        var path = Path.Combine(Cache, "source-" + (++_sources));
        File.WriteAllText(path, text);
        return path;
    }

    public ContentDeploymentFile Desired(
        string relative,
        string source,
        string entryId = "entry-a",
        string? sha256 = null,
        long? size = null,
        string origin = "content",
        string rootId = "game") =>
        new(
            entryId,
            new ContentFileTarget(rootId, relative),
            source,
            sha256 ?? AtomicFile.Sha256File(source),
            size ?? new FileInfo(source).Length,
            origin);

    public string Target(string relative) => Path.Combine(Root, relative);

    public void WriteTarget(string relative, string text)
    {
        var path = Target(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    public string ReadTarget(string relative) => File.ReadAllText(Target(relative));

    public string[] BackupFiles() =>
        Directory.Exists(Path.Combine(State, "backups"))
            ? Directory.GetFiles(Path.Combine(State, "backups"), "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .ToArray()
            : [];

    public static ContentDeploymentRequest Confirmed(string planHash) =>
        new("instance", Confirmed: true, ExpectedPlanHash: planHash);

    public static async Task<ContentDeploymentRequest> ConfirmedForAsync(
        ContentDeploymentEngine engine,
        IReadOnlyList<ContentDeploymentFile> desired,
        string instanceId = "instance",
        string method = ContentDeploymentMethods.Auto)
    {
        var plan = await engine.PlanAsync(instanceId, desired, method);
        return new ContentDeploymentRequest(
            instanceId,
            Confirmed: true,
            Method: method,
            ExpectedPlanHash: plan.PlanHash);
    }

    public void Dispose() => _tree.Dispose();
}

internal static class DeploymentTestEngineExtensions
{
    public static async Task<ContentDeploymentResult> ApplyConfirmedAsync(
        this ContentDeploymentEngine engine,
        string instanceId,
        IReadOnlyList<ContentDeploymentFile> desired,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default,
        string method = ContentDeploymentMethods.Auto)
    {
        var plan = await engine.PlanAsync(instanceId, desired, method, ct);
        return await engine.ApplyAsync(
                instanceId,
                desired,
                new ContentDeploymentRequest(
                    instanceId,
                    Confirmed: true,
                    Method: method,
                    ExpectedPlanHash: plan.PlanHash),
                progress,
                ct)
            .ConfigureAwait(false);
    }
}
