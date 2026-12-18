using System.Text.Json;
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
        result.Error!.Code.Should().Be("servers.unavailable");
        result.Payload.Should().BeOfType<LauncherServerBrowserList>();
        result.Fields.Should().Contain(field => field.Label == "Error");
    }

    [Fact]
    public async Task JsonForwardsMultiWarningChildrenDeduplicatedWithNextFallback()
    {
        var registry = new ServerBrowserRegistry();
        registry.Add(new MultiWarningBrowser());
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (ServerBrowserProductPlugin.Id,
                new ServerBrowserProductPlugin(registry),
                TrustLevel.Trusted));

        var run = await harness.RunAsync("--json", "servers");

        run.Exit.Should().Be(0, run.Written + run.Error);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        var warnings = data.GetProperty("warnings").EnumerateArray()
            .Select(item => item.GetString())
            .ToArray();
        warnings.Should().Equal(
            "first child warning",
            "second child warning",
            "legacy next fallback");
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
        payload.Warnings.Should().ContainSingle().Which.Should().Contain("null server entry");
        result.Fields.Should().Contain(field => field.Label == "Warning");
    }

    [Fact]
    public async Task ListMarksServersJoinableOnlyWhenTheBrowserSupportsJoin()
    {
        var registry = new ServerBrowserRegistry();
        registry.Add(new JoinCapableBrowser("eco:join", "Join"));
        registry.Add(new FakeBrowser("eco:plain", "Plain", "tcp://plain"));
        var command = new ServerBrowserCommand(new ServerBrowserSource(registry));

        var result = await command.HandleAsync(
            new ServerBrowserInput(), new NoContext(), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var servers = result.Payload.Should().BeOfType<LauncherServerBrowserList>().Subject.Servers;
        servers.Single(server => server.GameId == "eco:join").CanJoin.Should().BeTrue();
        servers.Single(server => server.GameId == "eco:plain").CanJoin.Should().BeFalse();
    }

    [Fact]
    public async Task JoinResolvesThePlanAndPassesConsentFlags()
    {
        var registry = new ServerBrowserRegistry();
        var browser = new JoinCapableBrowser("eco:join", "Join");
        registry.Add(browser);
        var command = new ServerBrowserJoinCommand(new ServerBrowserSource(registry));

        var result = await command.HandleAsync(
            new ServerBrowserJoinInput(
                Game: "eco:join",
                Server: "s1",
                Address: "ss14://s1.test",
                Confirm: true,
                AllowDownload: true,
                AcceptPolicy: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        var plan = result.Payload.Should().BeOfType<LauncherServerJoin>().Subject;
        plan.GameId.Should().Be("eco:join");
        plan.ServerId.Should().Be("s1");
        plan.Command.ToCommandLine().Should().Be("rl play join s1");
        result.Fields.Should().Contain(field =>
            field.Label == "Next" && field.Value == "rl play join s1");
        browser.LastRequest.Should().NotBeNull();
        browser.LastRequest!.Address.Should().Be("ss14://s1.test");
        browser.LastRequest.Confirmed.Should().BeTrue();
        browser.LastRequest.AllowDownload.Should().BeTrue();
        browser.LastRequest.AcceptPolicy.Should().BeTrue();
    }

    [Fact]
    public async Task JoinWithoutCapabilityIsATypedRefusalWithTheListNextCommand()
    {
        var registry = new ServerBrowserRegistry();
        registry.Add(new FakeBrowser("eco:plain", "Plain", "tcp://plain"));
        var command = new ServerBrowserJoinCommand(new ServerBrowserSource(registry));

        var result = await command.HandleAsync(
            new ServerBrowserJoinInput(Game: "eco:plain", Server: "s1", Confirm: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(ServerBrowserErrorCodes.JoinUnavailable);
        result.Error.Next.Should().Be("rl servers --game eco:plain");
        result.Fields.Should().Contain(field =>
            field.Label == "Next" && field.Value == "rl servers --game eco:plain");
    }

    [Fact]
    public async Task JoinInfersTheOnlyBrowserWhenGameIsOmitted()
    {
        var registry = new ServerBrowserRegistry();
        registry.Add(new JoinCapableBrowser("eco:join", "Join"));
        var command = new ServerBrowserJoinCommand(new ServerBrowserSource(registry));

        var result = await command.HandleAsync(
            new ServerBrowserJoinInput(Server: "s1", Confirm: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        result.Payload.Should().BeOfType<LauncherServerJoin>()
            .Which.GameId.Should().Be("eco:join");
    }

    [Fact]
    public async Task JoinRejectsAPlanForAnotherGameOrAnEmptyRoute()
    {
        var registry = new ServerBrowserRegistry();
        var wrongGame = new JoinCapableBrowser("eco:wrong", "Wrong")
        {
            ReturnGameId = "eco:other",
        };
        registry.Add(wrongGame);
        var command = new ServerBrowserJoinCommand(new ServerBrowserSource(registry));

        var first = await command.HandleAsync(
            new ServerBrowserJoinInput(Game: "eco:wrong", Server: "s1", Confirm: true),
            new NoContext(),
            CancellationToken.None);
        first.Succeeded.Should().BeFalse();
        first.Error!.Code.Should().Be(ServerBrowserErrorCodes.JoinRefused);

        var registryEmpty = new ServerBrowserRegistry();
        registryEmpty.Add(new JoinCapableBrowser("eco:empty", "Empty")
        {
            ReturnRoute = " ",
        });
        var second = await new ServerBrowserJoinCommand(new ServerBrowserSource(registryEmpty))
            .HandleAsync(
                new ServerBrowserJoinInput(Game: "eco:empty", Server: "s1", Confirm: true),
                new NoContext(),
                CancellationToken.None);
        second.Succeeded.Should().BeFalse();
        second.Error!.Code.Should().Be(ServerBrowserErrorCodes.JoinRefused);
    }

    [Fact]
    public async Task JoinPreservesAnAdapterRefusalCode()
    {
        var registry = new ServerBrowserRegistry();
        registry.Add(new JoinCapableBrowser("eco:refuse", "Refuse")
        {
            Failure = new ServerBrowserException(ServerBrowserErrorCodes.JoinUnknown, "no such server"),
        });
        var command = new ServerBrowserJoinCommand(new ServerBrowserSource(registry));

        var result = await command.HandleAsync(
            new ServerBrowserJoinInput(Game: "eco:refuse", Server: "missing", Confirm: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(ServerBrowserErrorCodes.JoinUnknown);
        result.Error.Message.Should().Contain("no such server");
        result.Error.Next.Should().Be("rl servers --game eco:refuse");
    }

    private sealed class JoinCapableBrowser(string gameId, string name)
        : IServerBrowser, IServerBrowserJoin
    {
        public string GameId => gameId;
        public string? ReturnGameId { get; init; }
        public string? ReturnRoute { get; init; }
        public Exception? Failure { get; init; }
        public ServerBrowserJoinRequest? LastRequest { get; private set; }

        public Task<LauncherServerBrowserList> ListAsync(
            ServerBrowserQuery query, CancellationToken ct = default) =>
            Task.FromResult(new LauncherServerBrowserList(
            [
                new LauncherServerBrowserView("s1", name, "ss14://s1.test", GameId),
            ]));

        public Task<LauncherServerJoin> ResolveJoinAsync(
            ServerBrowserJoinRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            if (Failure is not null)
                throw Failure;
            return Task.FromResult(new LauncherServerJoin(
                ReturnGameId ?? GameId,
                request.ServerId,
                "server",
                request.ServerId,
                new LauncherNextCommand(ReturnRoute ?? "play join", [request.ServerId]),
                "ready"));
        }
    }

    private sealed class MultiWarningBrowser : IServerBrowser
    {
        public string GameId => "eco:multi";

        public Task<LauncherServerBrowserList> ListAsync(
            ServerBrowserQuery query, CancellationToken ct = default) =>
            Task.FromResult(new LauncherServerBrowserList(
                [new LauncherServerBrowserView("s1", "Multi", "tcp://multi", GameId)],
                Next: "legacy next fallback")
            {
                Warnings =
                [
                    "first child warning",
                    "second child warning",
                    "first child warning",
                    "   ",
                ],
            });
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
