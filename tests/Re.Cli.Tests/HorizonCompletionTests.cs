using FluentAssertions;
using Re.Cli.Commands.Product;
using Re.Contracts.Commands;

namespace Re.Cli.Tests;

/// <summary>Horizon completion reads Horizon's own pending list, not Minecraft's instance store,
/// and filters it by the typed prefix.</summary>
public sealed class HorizonCompletionTests
{
    [Fact]
    public async Task CompletesHorizonInstancesByPrefixWithTheirDescription()
    {
        var listing = new FakeListing(
            new CompletionCandidate("demo", "Demo — own, latest"),
            new CompletionCandidate("survival", "Survival — own, v1"));
        var completer = new HorizonInstanceCompleter(listing);

        var candidates = await completer.CompleteAsync(
            new CompletionRequest("de", new Dictionary<string, object?>(), null),
            CancellationToken.None);

        candidates.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new CompletionCandidate("demo", "Demo — own, latest"));
        listing.Calls.Should().Be(1);
    }

    private sealed class FakeListing(params CompletionCandidate[] candidates)
        : IHorizonInstanceListing
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<CompletionCandidate>>(candidates);
        }
    }
}
