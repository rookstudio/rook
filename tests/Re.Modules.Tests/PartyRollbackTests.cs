using FluentAssertions;
using Re.Abi;
using Re.Product;

namespace Re.Modules.Tests;

public sealed class PartyRollbackTests
{
    [Fact]
    public void RejectionWithdrawsNewPartyProvidersAndRestoresReplacedOnes()
    {
        var registry = new PartyInviteRegistry();
        var source = new FakeSource("party:old");
        var joiner = new FakeJoiner("party:old");
        registry.AddSource(source);
        registry.AddJoiner(joiner);
        var sourcesBefore = registry.SourcesSnapshot;
        var joinersBefore = registry.JoinersSnapshot;

        registry.RemoveSource("party:old");
        registry.RemoveJoiner("party:old");
        registry.AddSource(new FakeSource("party:old"));
        registry.AddJoiner(new FakeJoiner("party:old"));
        registry.AddSource(new FakeSource("party:new"));
        registry.AddJoiner(new FakeJoiner("party:new"));

        LauncherModuleLoader.RollbackParty(registry, sourcesBefore, joinersBefore);

        registry.SourcesSnapshot.Select(entry => entry.SourceId)
            .Should().BeEquivalentTo(["party:old"]);
        registry.JoinersSnapshot.Select(entry => entry.SourceId)
            .Should().BeEquivalentTo(["party:old"]);
        registry.SourcesSnapshot.Single().Should().BeSameAs(source);
        registry.JoinersSnapshot.Single().Should().BeSameAs(joiner);
    }

    private sealed class FakeSource(string sourceId) : IPartyInviteSource
    {
        public string SourceId => sourceId;

        public Task<ActivePartyInvite?> CurrentAsync(CancellationToken ct = default) =>
            Task.FromResult<ActivePartyInvite?>(null);
    }

    private sealed class FakeJoiner(string sourceId) : IPartyJoinService
    {
        public string SourceId => sourceId;

        public Task<ProductCommandResult> JoinAsync(
            string code,
            bool launch,
            string? instance,
            bool confirmed,
            IExecutionContext context,
            CancellationToken ct = default) =>
            Task.FromResult(ProductCommandResult.Success("Joined", code));
    }
}
