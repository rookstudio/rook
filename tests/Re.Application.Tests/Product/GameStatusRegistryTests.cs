using FluentAssertions;
using Re.Product;

namespace Re.Application.Tests.Product;

public sealed class GameStatusRegistryTests
{
    [Fact]
    public async Task FlattensStaticContributionsThenProviderResults()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame("eco:static"));
        registry.AddProvider(new DelegateProvider(_ => Task.FromResult<IReadOnlyList<IGameStatus>>(
            [new FakeGame("eco:dynamic")])));

        var games = await registry.ListAsync();

        games.Select(game => game.Id).Should().Equal("eco:static", "eco:dynamic");
        registry.Revision.Should().Be(2);
    }

    [Fact]
    public async Task ScopedRegistrationHidesAndRestoresTheCard()
    {
        var registry = new GameStatusRegistry();
        var game = new FakeGame("eco:scoped");

        var handle = registry.Register(game);
        (await registry.ListAsync()).Should().ContainSingle().Which.Should().BeSameAs(game);

        handle.Suspend();
        handle.IsSuspended.Should().BeTrue();
        (await registry.ListAsync()).Should().BeEmpty();
        registry.StaticIds.Should().BeEmpty();

        handle.Resume();
        handle.IsSuspended.Should().BeFalse();
        (await registry.ListAsync()).Should().ContainSingle().Which.Should().BeSameAs(game);

        handle.Dispose();
        (await registry.ListAsync()).Should().BeEmpty();
        handle.Suspend();
        handle.Resume();
        handle.IsSuspended.Should().BeFalse();
    }

    [Fact]
    public async Task ProviderIsRequeriedOnEveryRead()
    {
        var reads = 0;
        var registry = new GameStatusRegistry();
        registry.AddProvider(new DelegateProvider(_ =>
        {
            reads++;
            return Task.FromResult<IReadOnlyList<IGameStatus>>([new FakeGame($"eco:{reads}")]);
        }));

        var first = await registry.ListAsync();
        var second = await registry.ListAsync();

        first.Select(game => game.Id).Should().Equal("eco:1");
        second.Select(game => game.Id).Should().Equal("eco:2");
        // Re-reading a provider's own contents is not a registration mutation.
        registry.Revision.Should().Be(1);
    }

    [Fact]
    public async Task AddAndRemoveChangeRevisionAndTheList()
    {
        var registry = new GameStatusRegistry();
        var changed = 0;
        registry.Changed += (_, _) => changed++;

        registry.Revision.Should().Be(0);
        registry.Add(new FakeGame("eco:one"));
        registry.Revision.Should().Be(1);

        // A duplicate id is not a mutation: the first registration keeps the card.
        registry.Add(new FakeGame("eco:one"));
        registry.Revision.Should().Be(1);

        var provider = new DelegateProvider(_ => Task.FromResult<IReadOnlyList<IGameStatus>>([]));
        registry.AddProvider(provider);
        registry.Revision.Should().Be(2);

        registry.Remove("eco:missing").Should().BeFalse();
        registry.Revision.Should().Be(2);

        registry.Remove("eco:one").Should().BeTrue();
        registry.Revision.Should().Be(3);
        (await registry.ListAsync()).Should().BeEmpty();

        registry.RemoveProvider(provider).Should().BeTrue();
        registry.RemoveProvider(provider).Should().BeFalse();
        registry.Revision.Should().Be(4);
        changed.Should().Be(4);
    }

    [Fact]
    public async Task DuplicateIdsKeepTheFirstRegistrationAcrossSources()
    {
        var staticGame = new FakeGame("eco:same");
        var providerGame = new FakeGame("eco:same");
        var registry = new GameStatusRegistry();
        registry.Add(staticGame);
        registry.AddProvider(new DelegateProvider(_ => Task.FromResult<IReadOnlyList<IGameStatus>>(
            [providerGame])));
        registry.AddProvider(new DelegateProvider(_ => Task.FromResult<IReadOnlyList<IGameStatus>>(
            [new FakeGame("eco:same")])));

        var games = await registry.ListAsync();

        games.Should().ContainSingle().Which.Should().BeSameAs(staticGame);
        registry.StaticIds.Should().Equal("eco:same");
        registry.ListConflicts().Should().Contain(conflict =>
            conflict.Id == "eco:same" && conflict.Winner == "static");
    }

    [Fact]
    public async Task AThrowingProviderIsSkippedWithoutHidingOtherGames()
    {
        var registry = new GameStatusRegistry();
        registry.AddProvider(new DelegateProvider(_ =>
            throw new InvalidOperationException("broken source")));
        registry.AddProvider(new DelegateProvider(_ => Task.FromResult<IReadOnlyList<IGameStatus>>(
            [new FakeGame("eco:health")])));

        var games = await registry.ListAsync();

        games.Should().ContainSingle().Which.Id.Should().Be("eco:health");
    }

    [Fact]
    public async Task ProvidersAreQueriedConcurrently()
    {
        var bothStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;

        async Task<IReadOnlyList<IGameStatus>> Probe(string id, CancellationToken ct)
        {
            if (Interlocked.Increment(ref started) == 2)
                bothStarted.TrySetResult();
            // A sequential read never lets the second provider start, so the first times out and
            // the assertion below sees a missing card instead of hanging forever.
            await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            return [new FakeGame(id)];
        }

        var registry = new GameStatusRegistry();
        registry.AddProvider(new DelegateProvider(ct => Probe("eco:a", ct)));
        registry.AddProvider(new DelegateProvider(ct => Probe("eco:b", ct)));

        var games = await registry.ListAsync();

        games.Select(game => game.Id).Should().BeEquivalentTo("eco:a", "eco:b");
    }

    private sealed class FakeGame(string id) : IGameStatus
    {
        public string Id => id;

        public string DisplayName => id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(id, id, true, "ready", []));
    }

    private sealed class DelegateProvider(
        Func<CancellationToken, Task<IReadOnlyList<IGameStatus>>> list) : IGameStatusProvider
    {
        public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default) =>
            list(ct);
    }
}
