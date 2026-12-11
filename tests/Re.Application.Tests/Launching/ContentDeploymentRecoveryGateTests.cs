using FluentAssertions;
using Re.Product;

namespace Re.Application.Launching;

public sealed class ContentDeploymentRecoveryGateTests
{
    [Fact]
    public async Task RecoveryRunsBeforeLaunchAndReportsTheCommittedRunAsAWarning()
    {
        var game = new FakeDeployment
        {
            Recovery = new ContentDeploymentRecovery(
                "main", true, "op-1", ContentDeploymentRecoveryOutcomes.RolledBack, []),
        };
        var registry = new GameStatusRegistry();
        registry.Add(game);

        var decision = await new ContentDeploymentRecoveryGate(registry)
            .PrepareLaunchAsync("eco:test", "main");

        decision.Allowed.Should().BeTrue();
        decision.Warnings.Should().ContainSingle()
            .Which.Should().Contain("op-1").And.Contain("rolled back");
        game.Recoveries.Should().Be(1);
    }

    [Fact]
    public async Task AnUnrecoverableJournalBlocksTheLaunch()
    {
        var game = new FakeDeployment
        {
            Failure = new ContentCapabilityException(
                ContentDeploymentErrorCodes.JournalInvalid, "the journal cannot be read"),
        };
        var registry = new GameStatusRegistry();
        registry.Add(game);

        var decision = await new ContentDeploymentRecoveryGate(registry)
            .PrepareLaunchAsync("eco:test", "main");

        decision.Allowed.Should().BeFalse();
        decision.BlockingReason.Should().Contain("cannot be read");
        decision.Next.Should().Be("rl content status --instance main");
    }

    [Fact]
    public async Task AContentOnlyGameNeedsNoRecovery()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeContentOnly());

        var decision = await new ContentDeploymentRecoveryGate(registry)
            .PrepareLaunchAsync("eco:content", "main");

        decision.Allowed.Should().BeTrue();
        decision.Warnings.Should().BeEmpty();
    }

    private sealed class FakeDeployment : IGameStatus, IContentDeployment
    {
        public string Id => "eco:test";

        public string DisplayName => "Test";

        public string GameId => Id;

        public int Recoveries { get; private set; }

        public ContentDeploymentRecovery Recovery { get; init; } = new(
            "main", false, null, ContentDeploymentRecoveryOutcomes.None, []);

        public Exception? Failure { get; init; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<ContentDeploymentState> InspectAsync(
            string instanceId, bool deep = false, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ContentDeploymentPlan> PlanAsync(
            string instanceId,
            string method = ContentDeploymentMethods.Auto,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ContentDeploymentRecovery> RecoverAsync(
            string instanceId, CancellationToken ct = default)
        {
            Recoveries++;
            return Failure is null
                ? Task.FromResult(Recovery with { InstanceId = instanceId })
                : Task.FromException<ContentDeploymentRecovery>(Failure);
        }

        public Task<ContentDeploymentResult> ApplyAsync(
            ContentDeploymentRequest request,
            IProgress<ContentApplyProgress>? progress = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ContentDeploymentResult> PurgeAsync(
            ContentDeploymentPurgeRequest request,
            IProgress<ContentApplyProgress>? progress = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeContentOnly : IGameStatus, IContentGame
    {
        public string Id => "eco:content";

        public string DisplayName => "Content";

        public string GameId => Id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentProfile>>([]);

        public Task<IReadOnlyList<ContentPackage>> SearchAsync(
            ContentQuery query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentPackage>>([]);

        public Task<ContentResolution> ResolveAsync(
            ContentPlanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentResolution(true, []));
    }
}
