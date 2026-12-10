using FluentAssertions;
using Re.Product;

namespace Re.Application.Launching;

public sealed class LauncherLaunchGateTests
{
    [Fact]
    public async Task AContentWarningNeverBlocks()
    {
        var gate = new LauncherLaunchGate(
            new FakeContent(new ContentUpdateGate(true, false, Warning: "content policy failed")),
            install: null);

        var decision = await gate.PrepareLaunchAsync("eco:test", null);

        decision.Allowed.Should().BeTrue();
        decision.Warnings.Should().ContainSingle().Which.Should().Be("content policy failed");
    }

    [Fact]
    public async Task AMandatoryInstallBlocksAndCarriesTheFix()
    {
        var gate = new LauncherLaunchGate(
            content: null,
            new FakeInstall(new GameUpdateGate(true, false, "stale client") { Next = "rl game update apply eco:test --yes" }));

        var decision = await gate.PrepareLaunchAsync("eco:test", "main");

        decision.Allowed.Should().BeFalse();
        decision.BlockingReason.Should().Be("stale client");
        decision.Next.Should().Be("rl game update apply eco:test --yes");
    }

    [Fact]
    public async Task BothWarningsAreKeptWhenNothingBlocks()
    {
        var gate = new LauncherLaunchGate(
            new FakeContent(new ContentUpdateGate(true, false, Warning: "content source unreachable")),
            new FakeInstall(new GameUpdateGate(true, true, Warning: "install source unreachable")));

        var decision = await gate.PrepareLaunchAsync("eco:test", null);

        decision.Allowed.Should().BeTrue();
        decision.Warnings.Should().HaveCount(2);
    }

    [Fact]
    public async Task NoGatesMeansAllowed()
    {
        var decision = await new LauncherLaunchGate().PrepareLaunchAsync("eco:test", null);

        decision.Allowed.Should().BeTrue();
        decision.Warnings.Should().BeEmpty();
    }

    private sealed class FakeContent(ContentUpdateGate gate) : IContentUpdateGate
    {
        public Task<ContentUpdateGate> PrepareLaunchAsync(
            string gameId,
            string? instanceId,
            CancellationToken ct = default) => Task.FromResult(gate);
    }

    private sealed class FakeInstall(GameUpdateGate gate) : IGameUpdateGate
    {
        public Task<GameUpdateGate> PrepareLaunchAsync(
            string gameId,
            string? instanceId,
            CancellationToken ct = default) => Task.FromResult(gate);
    }
}
