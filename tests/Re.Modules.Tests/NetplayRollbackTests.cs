using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;

namespace Re.Modules.Tests;

public sealed class NetplayRollbackTests
{
    [Fact]
    public void RejectionWithdrawsNewAdaptersAndRestoresReplacedOnes()
    {
        var registry = new NetplayGameRegistry();
        var original = new FakeNetplay("eco:old");
        registry.Register(original);
        var before = registry.Games.ToArray();

        registry.Remove("eco:old");
        registry.Register(new FakeNetplay("eco:old"));
        registry.Register(new FakeNetplay("eco:new"));

        LauncherModuleLoader.RollbackNetplay(registry, before);

        registry.Find("eco:new").Should().BeNull();
        registry.Find("eco:old").Should().BeSameAs(original);
    }

    private sealed class FakeNetplay(string id) : INetplayGame
    {
        public string GameId => id;

        public Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct) =>
            Task.FromResult<NetplayHostEndpoint?>(null);

        public Task<NetplayJoinResult> LaunchJoinAsync(
            string? instance,
            string host,
            int port,
            IExecutionContext context,
            CancellationToken ct) => Task.FromResult(new NetplayJoinResult(false));
    }
}
