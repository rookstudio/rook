using FluentAssertions;
using Re.Product;

namespace Re.Application.Tests.Product;

public sealed class ProviderRegistryGameStatusTests
{
    [Fact]
    public async Task DuplicateStaticKeepsFirstAndRecordsConflictWithoutRevisionBump()
    {
        var registry = new GameStatusRegistry();
        var first = new FakeGame("eco:same");
        registry.Add(first);
        var changed = 0;
        registry.Changed += (_, _) => changed++;

        registry.Add(new FakeGame("eco:same"));

        registry.Revision.Should().Be(1);
        changed.Should().Be(0);
        registry.StaticIds.Should().Equal("eco:same");
        registry.ListConflicts().Should().ContainSingle()
            .Which.Should().Be(new GameStatusConflict("eco:same", "static", "static"));
        (await registry.ListAsync()).Should().ContainSingle().Which.Should().BeSameAs(first);
    }

    [Fact]
    public async Task DuplicateProviderInstanceIsANoOp()
    {
        var reads = 0;
        var provider = new DelegateProvider(_ =>
        {
            reads++;
            return Task.FromResult<IReadOnlyList<IGameStatus>>([new FakeGame("eco:dynamic")]);
        });
        var registry = new GameStatusRegistry();
        registry.AddProvider(provider);
        var changed = 0;
        registry.Changed += (_, _) => changed++;

        registry.AddProvider(provider);

        registry.Revision.Should().Be(1);
        changed.Should().Be(0);
        (await registry.ListAsync()).Select(game => game.Id).Should().Equal("eco:dynamic");
        reads.Should().Be(1);
    }

    [Fact]
    public async Task RemoveAndRemoveProviderAdjustRevisionAndTheList()
    {
        var registry = new GameStatusRegistry();
        var first = new FakeGame("eco:a");
        var second = new FakeGame("eco:b");
        var firstProvider = new DelegateProvider(_ => Task.FromResult<IReadOnlyList<IGameStatus>>(
            [new FakeGame("eco:p1")]));
        var secondProvider = new DelegateProvider(_ => Task.FromResult<IReadOnlyList<IGameStatus>>(
            [new FakeGame("eco:p2")]));
        registry.Add(first);
        registry.Add(second);
        registry.AddProvider(firstProvider);
        registry.AddProvider(secondProvider);
        var changed = 0;
        registry.Changed += (_, _) => changed++;

        registry.Remove("eco:a").Should().BeTrue();
        registry.Remove("eco:a").Should().BeFalse();
        registry.RemoveProvider(firstProvider).Should().BeTrue();
        registry.RemoveProvider(firstProvider).Should().BeFalse();

        registry.Revision.Should().Be(6);
        changed.Should().Be(2);
        registry.StaticIds.Should().Equal("eco:b");
        (await registry.ListAsync()).Select(game => game.Id).Should().Equal("eco:b", "eco:p2");
    }

    [Fact]
    public async Task ListAsyncPreservesStaticThenProviderRegistrationOrder()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame("eco:a"));
        registry.Add(new FakeGame("eco:b"));
        registry.AddProvider(new DelegateProvider(_ => Task.FromResult<IReadOnlyList<IGameStatus>>(
            [new FakeGame("eco:p1")])));
        registry.AddProvider(new DelegateProvider(_ => Task.FromResult<IReadOnlyList<IGameStatus>>(
            [new FakeGame("eco:p2")])));

        (await registry.ListAsync()).Select(game => game.Id)
            .Should().Equal("eco:a", "eco:b", "eco:p1", "eco:p2");

        registry.Add(new FakeGame("eco:c"));

        (await registry.ListAsync()).Select(game => game.Id)
            .Should().Equal("eco:a", "eco:b", "eco:c", "eco:p1", "eco:p2");
    }

    [Fact]
    public async Task ListAsyncRecordsProviderConflicts()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame("eco:same"));
        registry.AddProvider(new DelegateProvider(_ =>
            Task.FromResult<IReadOnlyList<IGameStatus>>(
                [new FakeGame("eco:same"), new FakeGame("eco:extra")])));
        registry.AddProvider(new DelegateProvider(_ =>
            Task.FromResult<IReadOnlyList<IGameStatus>>([new FakeGame("eco:same")])));

        var games = await registry.ListAsync();

        games.Select(game => game.Id).Should().Equal("eco:same", "eco:extra");
        var conflicts = registry.ListConflicts();
        conflicts.Should().HaveCount(2);
        conflicts.Should().OnlyContain(conflict =>
            conflict.Id == "eco:same" && conflict.Winner == "static");
        conflicts.Should().OnlyContain(conflict =>
            conflict.Loser == "provider:DelegateProvider");
    }

    [Fact]
    public void ChangedFiresOncePerRealMutationAndNotForDuplicates()
    {
        var registry = new GameStatusRegistry();
        var changed = 0;
        registry.Changed += (_, _) => changed++;
        var game = new FakeGame("eco:one");
        var provider = new DelegateProvider(_ => Task.FromResult<IReadOnlyList<IGameStatus>>([]));

        registry.Add(game);
        registry.Add(new FakeGame("eco:one"));
        registry.AddProvider(provider);
        registry.AddProvider(provider);
        registry.Remove("eco:missing");
        registry.Remove("eco:one");
        registry.RemoveProvider(provider);
        registry.RemoveProvider(provider);

        changed.Should().Be(4);
        registry.Revision.Should().Be(4);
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
