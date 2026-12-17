using FluentAssertions;
using Re.Product;
using Re.Product.Api;

namespace Re.Modules.Tests;

public sealed class StagedGameStatusRegistryTests
{
    [Fact]
    public async Task AProviderIsVisibleDuringRegistrationButNotLiveBeforeCommit()
    {
        var live = new GameStatusRegistry();
        live.Add(new FakeStatus("live"));
        var staged = new StagedGameStatusRegistry(live);
        staged.AddProvider(new FakeProvider(new FakeStatus("provider")));

        (await staged.ListAsync()).Select(game => game.Id)
            .Should().BeEquivalentTo(["live", "provider"]);
        (await live.ListAsync()).Select(game => game.Id)
            .Should().BeEquivalentTo(["live"]);

        staged.Commit();

        (await live.ListAsync()).Select(game => game.Id)
            .Should().BeEquivalentTo(["live", "provider"]);
    }

    [Fact]
    public async Task ARejectedRegistrationLeavesTheLiveRegistryUntouched()
    {
        var live = new GameStatusRegistry();
        var staged = new StagedGameStatusRegistry(live);
        staged.Add(new FakeStatus("pending"));
        staged.AddProvider(new FakeProvider(new FakeStatus("provider")));

        (await staged.ListAsync()).Select(game => game.Id)
            .Should().BeEquivalentTo(["pending", "provider"]);
        (await live.ListAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ARejectedRegistrationLeavesNoChangedSubscription()
    {
        var live = new GameStatusRegistry();
        var staged = new StagedGameStatusRegistry(live);
        var raised = 0;
        staged.Changed += (_, _) => raised++;

        live.Add(new FakeStatus("before-commit"));
        raised.Should().Be(0);

        staged.Commit();
        live.Add(new FakeStatus("after-commit"));
        raised.Should().Be(1);
    }

    [Fact]
    public async Task ACommittedViewSeesLaterLiveChanges()
    {
        var live = new GameStatusRegistry();
        var staged = new StagedGameStatusRegistry(live);
        staged.Commit();

        live.Add(new FakeStatus("later"));

        (await staged.ListAsync()).Select(game => game.Id)
            .Should().BeEquivalentTo(["later"]);
    }

    [Fact]
    public void RemovingAProviderAddedDuringRegistrationLeavesNothingToRemove()
    {
        var live = new GameStatusRegistry();
        var staged = new StagedGameStatusRegistry(live);
        var provider = new FakeProvider(new FakeStatus("provider"));
        staged.AddProvider(provider);

        staged.RemoveProvider(provider).Should().BeTrue();

        staged.PendingProviders.Should().BeEmpty();
        staged.PendingProviderRemovals.Should().BeEmpty();
    }

    [Fact]
    public async Task RemovingALiveProviderIsDeferredUntilCommit()
    {
        var live = new GameStatusRegistry();
        var provider = new FakeProvider(new FakeStatus("provider"));
        live.AddProvider(provider);
        var staged = new StagedGameStatusRegistry(live);

        staged.RemoveProvider(provider).Should().BeTrue();
        staged.PendingProviderRemovals.Should().ContainSingle().Which.Should().BeSameAs(provider);
        (await staged.ListAsync()).Select(game => game.Id).Should().BeEquivalentTo(["provider"]);

        staged.Commit();
        staged.PendingProviderRemovals.Should().BeEmpty();
        (await staged.ListAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task NullAndEmptyProviderEntriesAreIgnoredDuringRegistration()
    {
        var live = new GameStatusRegistry();
        var staged = new StagedGameStatusRegistry(live);
        staged.AddProvider(new FakeProvider(
            null!, new FakeStatus(""), new FakeStatus("valid")));

        var games = await staged.ListAsync();

        games.Select(game => game.Id).Should().Equal("valid");
    }

    [Fact]
    public async Task CommittedIsolatedModuleProviderIsRefusedWithoutInvocation()
    {
        var live = new GameStatusRegistry();
        var provider = new FakeProvider(new FakeStatus("provider"));
        var staged = new StagedGameStatusRegistry(live, "isolated.provider", "isolated");
        staged.AddProvider(provider);

        staged.Commit();

        var list = () => live.ListAsync();
        var refusal = (await list.Should().ThrowAsync<ApiException>()).Which;
        refusal.Error.Code.Should().Be("sandbox.unavailable");
        refusal.Error.Details!["moduleId"].Should().Be("isolated.provider");
        provider.Calls.Should().Be(0);
        live.StaticIds.Should().BeEmpty();
    }

    [Fact]
    public void CommittedTrustedModuleProviderStillListsGames()
    {
        var live = new GameStatusRegistry();
        var provider = new FakeProvider(new FakeStatus("provider"));
        var staged = new StagedGameStatusRegistry(live, "trusted.provider", "in-process");
        staged.AddProvider(provider);

        staged.Commit();

        live.ListAsync().GetAwaiter().GetResult()
            .Select(game => game.Id).Should().Equal("provider");
        provider.Calls.Should().Be(1);
    }

    private sealed class FakeStatus : IGameStatus
    {
        public FakeStatus(string id) => Id = id;

        public string Id { get; }
        public string DisplayName => Id;
        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, string.Empty, []));
    }

    private sealed class FakeProvider(params IGameStatus[] games) : IGameStatusProvider
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<IGameStatus>>(games);
        }
    }
}
