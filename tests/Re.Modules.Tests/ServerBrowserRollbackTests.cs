using FluentAssertions;
using Re.Product;

namespace Re.Modules.Tests;

public sealed class ServerBrowserRollbackTests
{
    [Fact]
    public void RejectionWithdrawsNewBrowsersAndRestoresReplacedOnes()
    {
        var registry = new ServerBrowserRegistry();
        var original = new FakeBrowser("eco:old");
        registry.Add(original);
        var before = registry.List().ToArray();

        registry.Remove("eco:old");
        registry.Add(new FakeBrowser("eco:old"));
        registry.Add(new FakeBrowser("eco:new"));

        LauncherModuleLoader.RollbackServerBrowsers(registry, before);

        registry.List().Select(browser => browser.GameId).Should().BeEquivalentTo(["eco:old"]);
        registry.List().Single().Should().BeSameAs(original);
    }

    private sealed class FakeBrowser(string gameId) : IServerBrowser
    {
        public string GameId => gameId;

        public Task<LauncherServerBrowserList> ListAsync(
            ServerBrowserQuery query,
            CancellationToken ct = default) =>
            Task.FromResult(new LauncherServerBrowserList([]));
    }
}
