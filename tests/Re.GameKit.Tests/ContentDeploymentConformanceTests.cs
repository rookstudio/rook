using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

/// <summary>Shared conformance check for any <see cref="IContentDeployment"/> adapter: a missing
/// or wrong approved plan hash must refuse before any effect. It catches an adapter that rebuilds
/// its own request and applies a fresh plan instead of the plan the caller approved.</summary>
internal static class ContentDeploymentConformance
{
    public static async Task<IReadOnlyList<string>> InspectPlanIdentityAsync(
        IContentDeployment deployment,
        string instanceId,
        string method = ContentDeploymentMethods.Copy,
        CancellationToken ct = default)
    {
        var violations = new List<string>();
        var before = await deployment.InspectAsync(instanceId, deep: false, ct);

        var wrong = () => deployment.ApplyAsync(
            new ContentDeploymentRequest(
                instanceId,
                Confirmed: true,
                Method: method,
                ExpectedPlanHash: new string('0', 64)),
            progress: null,
            ct);
        if (!await RefusedPlanMismatchAsync(wrong))
            violations.Add("accepted a wrong approved plan hash");

        var missing = () => deployment.ApplyAsync(
            new ContentDeploymentRequest(
                instanceId,
                Confirmed: true,
                Method: method),
            progress: null,
            ct);
        if (!await RefusedPlanMismatchAsync(missing))
            violations.Add("accepted a missing approved plan hash");

        var after = await deployment.InspectAsync(instanceId, deep: false, ct);
        if (after.Files.Count != before.Files.Count
            || after.Files.Zip(before.Files).Any(pair =>
                pair.First.Target != pair.Second.Target
                || pair.First.State != pair.Second.State
                || pair.First.Sha256 != pair.Second.Sha256))
        {
            violations.Add("changed deployed files despite refusing the request");
        }
        return violations;
    }

    private static async Task<bool> RefusedPlanMismatchAsync(Func<Task<ContentDeploymentResult>> apply)
    {
        try
        {
            await apply();
            return false;
        }
        catch (ContentCapabilityException exception)
        {
            return exception.Code == ContentDeploymentErrorCodes.PlanMismatch;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return false;
        }
    }
}

public sealed class ContentDeploymentConformanceTests
{
    [Fact]
    public async Task AConformingAdapterRefusesMissingAndWrongPlanHashes()
    {
        using var fixture = new DeploymentFixture();
        var adapter = new EngineDeploymentAdapter(fixture, ignoresApprovedHash: false);

        var violations = await ContentDeploymentConformance.InspectPlanIdentityAsync(
            adapter, "instance");

        violations.Should().BeEmpty();
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task AnAdapterThatIgnoresTheApprovedHashIsCaught()
    {
        using var fixture = new DeploymentFixture();
        var adapter = new EngineDeploymentAdapter(fixture, ignoresApprovedHash: true);

        var violations = await ContentDeploymentConformance.InspectPlanIdentityAsync(
            adapter, "instance");

        violations.Should().NotBeEmpty();
        violations.Should().Contain(reason => reason.Contains("wrong approved plan hash"));
        File.Exists(fixture.Target("a.bin")).Should().BeTrue(
            "the non-conforming adapter applied its own fresh plan");
    }

    private sealed class EngineDeploymentAdapter(
        DeploymentFixture fixture,
        bool ignoresApprovedHash) : IContentDeployment
    {
        private readonly ContentDeploymentEngine _engine = fixture.Engine(
            defaultMethod: ContentDeploymentMethods.Copy);
        private readonly IReadOnlyList<ContentDeploymentFile> _desired =
        [
            fixture.Desired("a.bin", fixture.WriteSource("a.bin", "alpha")),
        ];

        public string GameId => "eco:conformance";

        public Task<ContentDeploymentState> InspectAsync(
            string instanceId, bool deep = false, CancellationToken ct = default) =>
            _engine.InspectAsync(instanceId, deep, ct);

        public Task<ContentDeploymentPlan> PlanAsync(
            string instanceId,
            string method = ContentDeploymentMethods.Auto,
            CancellationToken ct = default) =>
            _engine.PlanAsync(instanceId, _desired, method, ct);

        public async Task<ContentDeploymentResult> ApplyAsync(
            ContentDeploymentRequest request,
            IProgress<ContentApplyProgress>? progress = null,
            CancellationToken ct = default)
        {
            if (!ignoresApprovedHash)
                return await _engine.ApplyAsync(
                    request.InstanceId, _desired, request, progress, ct);

            var fresh = await _engine.PlanAsync(
                request.InstanceId, _desired, request.Method, ct);
            return await _engine.ApplyAsync(
                request.InstanceId,
                _desired,
                request with { ExpectedPlanHash = fresh.PlanHash },
                progress,
                ct);
        }

        public Task<ContentDeploymentRecovery> RecoverAsync(
            string instanceId, CancellationToken ct = default) =>
            _engine.RecoverAsync(instanceId, ct);

        public Task<ContentDeploymentResult> PurgeAsync(
            ContentDeploymentPurgeRequest request,
            IProgress<ContentApplyProgress>? progress = null,
            CancellationToken ct = default) =>
            _engine.PurgeAsync(request.InstanceId, request, progress, ct);
    }
}
