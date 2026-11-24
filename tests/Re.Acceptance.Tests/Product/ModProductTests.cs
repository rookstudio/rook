
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Host;
using Re.Testing;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;
using Respect.CommandLine;
using Spectre.Console;
using ModProductPlugin = Re.Cli.App.ModProductPlugin;

namespace Re.Acceptance.Tests.Product;

public sealed class ModProductTests
{
    private const string SearchUrlPrefix = "https://api.modrinth.com/v2/search?";

    [Fact]
    public async Task FabricSearchUsesInstanceFacetsAndDoesNotMutateDesiredState()
    {
        await using var fixture = await Fixture.StartAsync(loader: true);
        var writesBeforeSearch = fixture.Store.SetCount;

        var result = await fixture.RunAsync("minecraft", "mod", "search", "performance", "--instance", "main");

        result.Exit.Should().Be(0, result.Output);
        result.Output.Should().Contain("Sodium").And.Contain("modrinth:sodium");
        fixture.Transport.Requested.Should().ContainSingle()
            .Which.Should().Contain("query=performance")
            .And.Contain("versions%3A1.20.1")
            .And.Contain("categories%3Afabric");
        fixture.Store.SetCount.Should().Be(writesBeforeSearch);
    }

    [Fact]
    public async Task VanillaSearchReturnsTypedUnsupportedFailureWithoutNetworkAccess()
    {
        await using var fixture = await Fixture.StartAsync(loader: false);

        var result = await fixture.RunAsync("minecraft", "mod", "search", "maps", "--instance", "main");

        result.Exit.Should().Be(1);
        result.Output.Should().Contain("mod.search.unsupported")
            .And.Contain("Vanilla")
            .And.Contain("compatibility");
        fixture.Transport.Requested.Should().BeEmpty();
    }

    [Fact]
    public async Task ABuildWithoutReconciliationExposesOnlyReadOnlyModSearch()
    {
        await using var fixture = await Fixture.StartAsync(loader: true);

        var help = await fixture.RunAsync("minecraft", "mod", "--help");
        var json = await fixture.RunAsync(
            "--json", "minecraft", "mod", "search", "performance", "--instance", "main");

        // The write surface materializes a mods generation, which needs a reconciliation workflow;
        // a build wired without one degrades to search only, never to a direct-FS install path.
        help.Output.Should().Contain("search")
            .And.NotContain("add")
            .And.NotContain("install")
            .And.NotContain("update")
            .And.NotContain("remove")
            .And.NotContain("enable")
            .And.NotContain("disable");
        json.Exit.Should().Be(0, json.Output);
        using var document = JsonDocument.Parse(json.Output);
        document.RootElement.ToString().Should().Contain("modrinth:sodium");
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly HttpClient _client;
        private readonly StringWriter _output;
        private readonly StringWriter _error;

        private Fixture(
            PluginHost host,
            CommandLineApplication app,
            CountingStore store,
            ModrinthHttp transport,
            HttpClient client,
            StringWriter output,
            StringWriter error)
        {
            Host = host;
            App = app;
            Store = store;
            Transport = transport;
            _client = client;
            _output = output;
            _error = error;
        }

        private PluginHost Host { get; }
        private CommandLineApplication App { get; }
        public CountingStore Store { get; }
        public ModrinthHttp Transport { get; }

        public static async Task<Fixture> StartAsync(bool loader)
        {
            var store = new CountingStore();
            var transport = new ModrinthHttp(
                Encoding.UTF8.GetBytes(
                    "{\"hits\":[{\"project_id\":\"sodium\",\"title\":\"Sodium\","
                    + "\"description\":\"Renderer optimization\",\"author\":\"author\","
                    + "\"versions\":[],\"downloads\":42,\"categories\":[\"fabric\"]}],"
                    + "\"total_hits\":1,\"offset\":0,\"limit\":20}"));
            var client = new HttpClient(transport);
            var minecraft = new MinecraftPlugin(
                client, new EmptyMetaSource(), Path.GetTempPath());
            var host = new PluginHost(
                store, new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
            host.AddPlugin(MinecraftPlugin.Id, minecraft, TrustLevel.Signed);
            host.AddPlugin(ModProductPlugin.Id, new ModProductPlugin(minecraft), TrustLevel.Signed);
            await host.BuildAsync();
            await minecraft.CreateInstanceAsync(new CreateMinecraftInstance(
                "main", "Main", "1.20.1",
                loader ? MinecraftLoader.Fabric("0.15.11") : null,
                DesiredModRevision: 7));

            var output = new StringWriter();
            var error = new StringWriter();
            var app = ReCliApplication.Create(host, new ApplicationOptions
            {
                Name = "rl-test",
                StandardOutput = output,
                StandardError = error,
                Terminal = TerminalCapabilities.Plain,
            });
            return new Fixture(host, app, store, transport, client, output, error);
        }

        public async Task<Run> RunAsync(params string[] args)
        {
            _output.GetStringBuilder().Clear();
            _error.GetStringBuilder().Clear();
            var previous = AnsiConsole.Console;
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(_output),
            });
            try
            {
                var exit = await App.RunAsync(args);
                return new Run(exit, _output.ToString(), _error.ToString());
            }
            finally
            {
                AnsiConsole.Console = previous;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DeactivateAsync();
            _client.Dispose();
            _output.Dispose();
            _error.Dispose();
        }
    }

    private sealed class CountingStore : IStore
    {
        private readonly InMemoryStore _inner = new();
        public int SetCount { get; private set; }

        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => _inner.GetAsync<T>(entity, ct);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
            where T : class
        {
            SetCount++;
            return _inner.SetAsync(entity, value, ct);
        }

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => _inner.DeleteAsync<T>(entity, ct);

        public IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            CancellationToken ct = default) where T : class => _inner.QueryAsync<T>(ct);
    }

    private sealed class ModrinthHttp(byte[] response) : HttpMessageHandler
    {
        public List<string> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var url = request.RequestUri!.ToString();
            Requested.Add(url);
            return Task.FromResult(url.StartsWith(SearchUrlPrefix, StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(response),
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class EmptyMetaSource : IMetaSource
    {
        public Task<IReadOnlyList<MetaComponentRef>> GetIndexAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MetaComponentRef>>([]);

        public Task<MetaComponent?> GetComponentAsync(
            string uid, string version, CancellationToken ct = default) =>
            Task.FromResult<MetaComponent?>(null);
    }

    private sealed record Run(int Exit, string Output, string Error);
}
