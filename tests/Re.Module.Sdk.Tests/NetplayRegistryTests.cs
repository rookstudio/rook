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
