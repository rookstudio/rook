using FluentAssertions;
using Re.Product;

namespace Re.Modules.Tests;

/// <summary>A commit is one admission step: a later malformed or throwing contribution must not
/// leave an earlier sibling live under a module the loader will report as rejected.</summary>
public sealed class StagedGameStatusCommitTests
{
    [Fact]
    public void AThrowingIdBeforeCommitLeavesNoSiblingRegistered()
    {
        var live = new GameStatusRegistry();
        var staged = new StagedGameStatusRegistry(live);
        staged.Add(new Status("first"));
        staged.Add(new ThrowingStatus());

        var commit = () => staged.Commit();

        commit.Should().Throw<InvalidOperationException>();
        live.StaticIds.Should().BeEmpty();
        live.Revision.Should().Be(0);
    }

    [Fact]
    public void AThrowingChangedSubscriberRollsBackTheAddedGames()
    {
        var live = new GameStatusRegistry();
        var staged = new StagedGameStatusRegistry(live);
        staged.Add(new Status("first"));
        live.Changed += (_, _) => throw new InvalidOperationException("subscriber failed");

        var commit = () => staged.Commit();

        commit.Should().Throw<InvalidOperationException>();
        live.StaticIds.Should().BeEmpty();
    }

    private sealed class Status(string id) : IGameStatus
    {
        public string Id => id;

        public string DisplayName => id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(id, id, true, string.Empty, []));
    }

    private sealed class ThrowingStatus : IGameStatus
    {
        public string Id => throw new InvalidOperationException("id unavailable");

        public string DisplayName => "throwing";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus("throwing", "throwing", true, string.Empty, []));
    }
}
