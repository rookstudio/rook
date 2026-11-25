
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Cli.Commands.Product;
using Re.Eco.Minecraft;
using Re.Host;
using Re.Product;
using Re.Testing;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;
using Respect.CommandLine;
using Spectre.Console;
using VersionProductPlugin = Re.Cli.App.VersionProductPlugin;

namespace Re.Acceptance.Tests.Product;

public sealed class VersionProductTests
{
    [Fact]
    public async Task ProductionHelpAdvertisesTheRegisteredVersionCommands()
    {
        await using var launcher = await Launcher.StartAsync();

        var root = await launcher.RunAsync("--help");
        var minecraft = await launcher.RunAsync("minecraft", "--help");
        var version = await launcher.RunAsync("minecraft", "version", "--help");

        root.Output.Should().Contain("minecraft");
        minecraft.Output.Should().Contain("version");
        version.Output.Should().Contain("list").And.Contain("show").And.Contain("refresh");
        launcher.Transport.Requested.Should().BeEmpty();
    }

    [Fact]
    public async Task RefreshRefusesWithoutSourceConsentAndReachesNothing()
    {
        await using var fixture = await Fixture.StartAsync();

        var result = await fixture.RunAsync("minecraft", "version", "refresh");

        result.Exit.Should().Be(1);
        result.Output.Should().Contain("--allow-sources");
        fixture.Source.IndexReads.Should().Be(0,
            "a refused refresh must not reach the metadata source");
    }

    [Fact]
    public async Task RefreshWithConsentReachesTheSourceAndReportsTheVersionCount()
    {
        await using var fixture = await Fixture.StartAsync();

        var result = await fixture.RunAsync("minecraft", "version", "refresh", "--allow-sources", "all");

        result.Exit.Should().Be(0, result.Output);
        result.Output.Should().Contain("Versions").And.Contain("1");
        fixture.Source.IndexReads.Should().Be(1,
            "a consented refresh reads the source live to prove reachability");
    }

    [Fact]
    public async Task AfterRefreshTheGovernedCatalogServesListingsWithoutTouchingTheSource()
    {
        await using var fixture = await Fixture.StartAsync();

        var refresh = await fixture.RunAsync("minecraft", "version", "refresh", "--allow-sources", "all");
        var vanilla = await fixture.RunAsync("minecraft", "version", "list");
        var fabric = await fixture.RunAsync("minecraft", "version", "list", "--loader", "fabric");
        var show = await fixture.RunAsync("minecraft", "version", "show", "0.16.0", "--loader", "fabric");

        refresh.Output.Should().Contain("governed catalog");
        vanilla.Output.Should().Contain("Minecraft versions").And.Contain("1.20.1");
        fabric.Output.Should().Contain("Fabric versions").And.Contain("0.16.0").And.Contain("1.20.1");
        show.Output.Should().Contain("Loader").And.Contain("Fabric");
        fixture.Source.IndexReads.Should().Be(1,
            "the refresh read the source once; every later listing replays the governed catalog");
    }

    [Fact]
    public async Task ListShowsVanillaAndCompatibleSupportedFabricMetadata()
    {
        await using var fixture = await Fixture.StartAsync();

        var vanilla = await fixture.RunAsync("minecraft", "version", "list");
        var fabric = await fixture.RunAsync("minecraft", "version", "list", "--loader", "fabric");

        vanilla.Exit.Should().Be(0, vanilla.Output);
        vanilla.Output.Should().Contain("Minecraft versions").And.Contain("1.20.1")
            .And.Contain("supported");
        fabric.Exit.Should().Be(0, fabric.Output);
        fabric.Output.Should().Contain("Fabric versions")
            .And.Contain("0.16.0")
            .And.Contain("1.20.1")
            .And.Contain("0.15.0")
            .And.Contain("1.19.4")
            .And.Contain("all versions");
        fixture.Transport.Requested.Should().BeEmpty();
    }

    [Fact]
    public async Task LoaderListCanBeNarrowedToOneMinecraftVersion()
    {
        await using var fixture = await Fixture.StartAsync();

        var filtered = await fixture.RunAsync(
            "minecraft", "version", "list", "--loader", "fabric", "--minecraft", "1.19.4");

        filtered.Exit.Should().Be(0, filtered.Output);
        filtered.Output.Should().Contain("0.15.0")
            .And.Contain("0.17.0")
            .And.NotContain("0.16.0");
    }

    [Fact]
    public async Task LoaderListingReadsTheCatalogOnceForAllMinecraftVersions()
    {
        await using var fixture = await Fixture.StartAsync();

        var fabric = await fixture.RunAsync("minecraft", "version", "list", "--loader", "fabric");

        fabric.Exit.Should().Be(0, fabric.Output);
        fixture.Source.IndexReads.Should().Be(1,
            "one loader listing projects every Minecraft version from a single catalog read");
    }

    [Fact]
    public async Task APromotedLoaderIsListedWithoutTheUnsupportedFlag()
    {
        // Forge (like Quilt, NeoForge and LiteLoader) launches through a ReLib tier, so the catalog
        // now marks it supported and `version list` shows it without --unsupported. The flag used to
        // hide every non-Fabric loader; the ceiling is lifted — only a loader with no ReLib metadata
        // source (e.g. Rift) stays genuinely unsupported.
        await using var fixture = await Fixture.StartAsync();

        var shown = await fixture.RunAsync("minecraft", "version", "list", "--loader", "forge");

        shown.Exit.Should().Be(0, shown.Output);
        shown.Output.Should().Contain("Forge versions").And.Contain("47.3.0");
    }

    [Fact]
    public async Task ShowReturnsMetadataOnlyForVanillaAndLoaderEntries()
    {
        await using var fixture = await Fixture.StartAsync();

        var vanilla = await fixture.RunAsync("minecraft", "version", "show", "1.20.1");
        var fabric = await fixture.RunAsync(
            "minecraft", "version", "show", "0.16.0", "--loader", "fabric");

        vanilla.Exit.Should().Be(0, vanilla.Output);
        vanilla.Output.Should().Contain("Profile").And.Contain("Vanilla")
            .And.Contain("Release type").And.Contain("release");
        fabric.Exit.Should().Be(0, fabric.Output);
        fabric.Output.Should().Contain("Loader").And.Contain("Fabric")
            .And.Contain("Minecraft").And.Contain("1.20.1")
            .And.Contain("Supported").And.Contain("yes");
        fixture.Source.ComponentReads.Should().Be(0,
            "version show must remain an index-only metadata operation");
        fixture.Transport.Requested.Should().BeEmpty();
    }

    [Fact]
    public async Task JsonListingsCarryTypedVersionAndLoaderPayloads()
    {
        await using var fixture = await Fixture.StartAsync();

        var vanilla = await fixture.RunAsync("--json", "minecraft", "version", "list");
        vanilla.Exit.Should().Be(0, vanilla.Output + vanilla.Error);
        using (var document = JsonDocument.Parse(vanilla.Output.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("schemaVersion").GetInt32().Should().Be(LauncherContract.Version);
            var versions = data.GetProperty("payload").GetProperty("versions");
            versions.GetArrayLength().Should().Be(1);
            versions[0].GetProperty("version").GetString().Should().Be("1.20.1");
            versions[0].GetProperty("releaseType").GetString().Should().Be("release");
            versions[0].GetProperty("recommended").GetBoolean().Should().BeTrue();
            versions[0].GetProperty("supported").GetBoolean().Should().BeTrue();
        }

        var fabric = await fixture.RunAsync(
            "--json", "minecraft", "version", "list", "--loader", "fabric");
        fabric.Exit.Should().Be(0, fabric.Output + fabric.Error);
        using var listed = JsonDocument.Parse(fabric.Output.Trim());
        var payload = listed.RootElement.GetProperty("data").GetProperty("payload");
        payload.GetProperty("loader").GetString().Should().Be("fabric");
        payload.GetProperty("versions")[0].GetProperty("version").GetString()
            .Should().Be("0.16.0");
        payload.GetProperty("versions")[0].GetProperty("uid").GetString()
            .Should().Be("net.fabricmc.fabric-loader");
        payload.GetProperty("versions")[0].GetProperty("minecraftCompatibility").GetString()
            .Should().Be("1.20.1");
    }

    [Fact]
    public async Task UnknownLoaderFailsClearlyWithoutMutatingAnything()
    {
        await using var fixture = await Fixture.StartAsync();

        var result = await fixture.RunAsync("minecraft", "version", "list", "--loader", "unknown");

        // --loader is a closed enum now, so a bad value is a usage error caught at bind time (exit 2),
        // and the message names the accepted set instead of a bare "not known". A usage diagnostic is
        // written to standard error, not the rendered output.
        result.Exit.Should().Be(2);
        result.Error.Should().Contain("fabric, quilt, forge, neoforge, liteloader");
        fixture.Source.ComponentReads.Should().Be(0);
        fixture.Transport.Requested.Should().BeEmpty();
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly HttpClient _client;
        private readonly StringWriter _output;
        private readonly StringWriter _error;

        private Fixture(
            PluginHost host,
            CommandLineApplication app,
            RecordingSource source,
            CannedHttp transport,
            HttpClient client,
            StringWriter output,
            StringWriter error)
        {
            Host = host;
            App = app;
            Source = source;
            Transport = transport;
            _client = client;
            _output = output;
            _error = error;
        }

        private PluginHost Host { get; }
        private CommandLineApplication App { get; }
        public RecordingSource Source { get; }
        public CannedHttp Transport { get; }

        public static async Task<Fixture> StartAsync()
        {
            var source = new RecordingSource(
            [
                Reference(WellKnownUids.Minecraft, "1.20.1", ComponentKind.Game,
                    "release", "2023-06-12T13:25:51Z", recommended: true),
                Reference(WellKnownUids.Fabric, "0.16.0", ComponentKind.Loader,
                    "release", "2024-07-01T00:00:00Z", recommended: true,
                    mcVersion: "1.20.1"),
                Reference(WellKnownUids.Fabric, "0.17.0", ComponentKind.Loader,
                    "release", "2024-08-01T00:00:00Z"),
                Reference(WellKnownUids.Fabric, "0.15.0", ComponentKind.Loader,
                    mcVersion: "1.19.4"),
                Reference(WellKnownUids.Forge, "47.3.0", ComponentKind.Loader,
                    mcVersion: "1.20.1"),
            ]);
            var transport = new CannedHttp();
            var client = new HttpClient(transport);
            var minecraft = new MinecraftPlugin(client, source, Path.GetTempPath());
            var host = new PluginHost(
                new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(),
                new InMemorySecretVault());
            host.AddPlugin(
                PlatformVocabularyPlugin.PluginId,
                new PlatformVocabularyPlugin(),
                TrustLevel.Trusted);
            host.AddPlugin(MinecraftPlugin.Id, minecraft, TrustLevel.Signed);
            host.AddPlugin(
                VersionProductPlugin.Id,
                new VersionProductPlugin(minecraft),
                TrustLevel.Signed);
            await host.BuildAsync();

            var output = new StringWriter();
            var error = new StringWriter();
            var app = ReCliApplication.Create(host, new ApplicationOptions
            {
                Name = "rl-test",
                StandardOutput = output,
                StandardError = error,
                Terminal = TerminalCapabilities.Plain,
            });
            return new Fixture(host, app, source, transport, client, output, error);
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

    private sealed class RecordingSource(IReadOnlyList<MetaComponentRef> index) : IMetaSource
    {
        public int IndexReads { get; private set; }
        public int ComponentReads { get; private set; }

        public Task<IReadOnlyList<MetaComponentRef>> GetIndexAsync(
            CancellationToken ct = default)
        {
            IndexReads++;
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(index);
        }

        public Task<MetaComponent?> GetComponentAsync(
            string uid,
            string version,
            CancellationToken ct = default)
        {
            ComponentReads++;
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<MetaComponent?>(null);
        }
    }

    private static MetaComponentRef Reference(
        string uid,
        string version,
        ComponentKind kind,
        string? releaseType = null,
        string? releaseTime = null,
        bool recommended = false,
        string? mcVersion = null) => new()
    {
        Uid = uid,
        Version = version,
        Name = version,
        Kind = kind,
        ReleaseType = releaseType,
        ReleaseTime = releaseTime,
        Recommended = recommended,
        McVersion = mcVersion,
    };

    private sealed record Run(int Exit, string Output, string Error);
}
