using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;

namespace Re.Module.Sdk.Tests;

/// <summary>The registry is seeded by every composition, so a game can contribute its adapter even
/// when the optional netplay provider loads before or after it.</summary>
public sealed class NetplayRegistryTests
{
    [Fact]
    public void ModuleServices_SeedsTheRegistry()
    {
        var services = new ModuleServices();
        services.Find<NetplayGameRegistry>().Should().NotBeNull();
    }

    [Fact]
    public void Registry_FindsAdaptersCaseInsensitively()
    {
        var registry = new NetplayGameRegistry();
        registry.Register(new Adapter("Minecraft"));

        registry.Find("minecraft").Should().NotBeNull();
        registry.Find("MINECRAFT").Should().NotBeNull();
        registry.Find("other").Should().BeNull();
        registry.Games.Should().ContainSingle();
    }

    [Fact]
    public void Registry_MatchesTheDocumentedEcoAliasAfterAnExactId()
    {
        var registry = new NetplayGameRegistry();
        var shortAdapter = new Adapter("minecraft");
        registry.Register(shortAdapter);

        registry.Find("eco:minecraft").Should().BeSameAs(shortAdapter);
        registry.Find("ECO:MINECRAFT").Should().BeSameAs(shortAdapter);

        var qualified = new Adapter("eco:other");
        registry.Register(qualified);
        registry.Find("other").Should().BeSameAs(qualified);

        // An exact registration always wins over the alias.
        var exact = new Adapter("eco:minecraft");
        registry.Register(exact);
        registry.Find("eco:minecraft").Should().BeSameAs(exact);
        registry.Find("minecraft").Should().BeSameAs(shortAdapter);
        registry.Find("eco:").Should().BeNull();
        registry.Find("eco:none").Should().BeNull();
    }

    [Fact]
    public void Registry_RemoveStaysExact()
    {
        var registry = new NetplayGameRegistry();
        var adapter = new Adapter("minecraft");
        registry.Register(adapter);

        registry.Remove("eco:minecraft").Should().BeFalse();
        registry.Find("minecraft").Should().BeSameAs(adapter);
        registry.Remove("minecraft").Should().BeTrue();
    }

    [Fact]
    public void Registry_RejectsDuplicateGameAdapters()
    {
        var registry = new NetplayGameRegistry();
        registry.Register(new Adapter("minecraft"));

        var act = () => registry.Register(new Adapter("minecraft"));

        act.Should().Throw<InvalidOperationException>().WithMessage("*already registered*");
    }

    private sealed class Adapter(string id) : INetplayGame
    {
        public string GameId => id;

        public Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct) =>
            Task.FromResult<NetplayHostEndpoint?>(null);

        public Task<NetplayJoinResult> LaunchJoinAsync(
            string? instance,
            string host,
            int port,
            IExecutionContext context,
            CancellationToken ct) =>
            Task.FromResult(new NetplayJoinResult(false, "not a real game"));
    }
}
