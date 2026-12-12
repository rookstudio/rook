using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Cli.App;
using Re.Product;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class ServerBrowserCommandTests
{
    [Fact]
    public async Task AggregatesNeutralServerListsFromInstalledBrowsers()
    {
        var registry = new ServerBrowserRegistry();
        registry.Add(new FakeBrowser("eco:ss14", "Carp", "ss14://carp.test"));
        var command = new ServerBrowserCommand(new ServerBrowserSource(registry));

        var result = await command.HandleAsync(
            new ServerBrowserInput(Game: "eco:ss14", Limit: 10),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var payload = result.Payload.Should().BeOfType<LauncherServerBrowserList>().Subject;
        payload.Servers.Should().ContainSingle().Which.Address.Should().Be("ss14://carp.test");
    }

    [Fact]
    public async Task ANamedGameThatIsNotInstalledIsARefusal()
    {
        var command = new ServerBrowserCommand(new ServerBrowserSource(new ServerBrowserRegistry()));

        var result = await command.HandleAsync(
            new ServerBrowserInput(Game: "eco:missing"),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Fields.Should().Contain(field => field.Label == "Error");
    }

    [Fact]
    public async Task NullResultsAndNullEntriesAreWarningsNotCrashes()
    {
        var registry = new ServerBrowserRegistry();
        registry.Add(new NullBrowser());
        var command = new ServerBrowserCommand(new ServerBrowserSource(registry));

        var result = await command.HandleAsync(
            new ServerBrowserInput(Game: "eco:null", Limit: 10),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var payload = result.Payload.Should().BeOfType<LauncherServerBrowserList>().Subject;
        payload.Servers.Should().ContainSingle().Which.Id.Should().Be("good");
        result.Fields.Should().Contain(field => field.Label == "Warning");
    }

    private sealed class NullBrowser : IServerBrowser
    {
        public string GameId => "eco:null";

        public Task<LauncherServerBrowserList> ListAsync(
            ServerBrowserQuery query, CancellationToken ct = default) =>
            Task.FromResult<LauncherServerBrowserList>(new(
            [
                null!,
                new LauncherServerBrowserView("good", "Good", "tcp://good", "eco:null"),
            ]));
    }

    private sealed class FakeBrowser(string gameId, string name, string address) : IServerBrowser
    {
        public string GameId => gameId;

        public Task<LauncherServerBrowserList> ListAsync(
            ServerBrowserQuery query, CancellationToken ct = default) =>
            Task.FromResult(new LauncherServerBrowserList(
            [
                new LauncherServerBrowserView(address, name, address, gameId, Players: 2),
            ]));
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public ILogger Log => NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new NoServices();

        private sealed class NoServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
