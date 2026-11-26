using FluentAssertions;
using Re.Abi;
using Re.Eco.Terraria;
using Re.Module.Terraria;
using Re.Steam;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>The product surface must not turn a Steam handoff into a supervised exit or a
/// success sentence. These tests go through the real Terraria operations adapter.</summary>
public sealed class TerrariaLaunchOutcomeProductTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-product", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task AcceptedSteamLaunchIsReportedAsAnExternalHandoff()
    {
        var (game, mods) = Game(vanilla: true, tModLoader: true);
        var operations = new TerrariaOperations(
            game, mods, catalog: null!, operationProgress: null);

        var result = await operations.ExecuteAsync(
            "terraria.play",
            new TerrariaPlayInput(TerrariaEdition.TModLoader, AllowLaunch: true),
            new NoContext(),
            default);

        result.Succeeded.Should().BeTrue();
        var payload = result.Payload.Should().BeOfType<TerrariaActionResult>().Subject;
        payload.LaunchOutcome.Should().Be(TerrariaLaunchOutcome.ExternalHandoff);
        payload.Steam!.ExitCode.Should().Be(0);
        result.Fields.Should().Contain(field =>
            field.Label == "Launch outcome"
            && (field.Value ?? string.Empty).Contains(
                "handed to Steam", StringComparison.Ordinal));
        result.Fields.Should().NotContain(field =>
            (field.Value ?? string.Empty).Contains(
                "exited successfully", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RefusedSteamLaunchIsReportedWithoutAnExitCode()
    {
        var (game, mods) = Game(vanilla: false, tModLoader: true);
        var operations = new TerrariaOperations(
            game, mods, catalog: null!, operationProgress: null);

        var result = await operations.ExecuteAsync(
            "terraria.play",
            new TerrariaPlayInput(TerrariaEdition.TModLoader, AllowLaunch: true),
            new NoContext(),
            default);

        result.Succeeded.Should().BeFalse();
        var payload = result.Payload.Should().BeOfType<TerrariaActionResult>().Subject;
        payload.LaunchOutcome.Should().Be(TerrariaLaunchOutcome.Refused);
        payload.Steam.Should().BeNull();
        result.Fields.Should().Contain(field =>
            field.Label == "Launch outcome"
            && (field.Value ?? string.Empty).Contains(
                "refused", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task StatusShowsLastLoginAndLeavesOwnershipUnknown()
    {
        var (game, mods) = Game(vanilla: true, tModLoader: true);
        Directory.CreateDirectory(Path.Combine(_root, "steam", "config"));
        await File.WriteAllTextAsync(
            Path.Combine(_root, "steam", "config", "loginusers.vdf"),
            """
            "users"
            {
                "76561198000000002"
                {
                    "AccountName" "newer"
                    "PersonaName" "Newer Player"
                    "Timestamp" "1795703946"
                }
            }
            """);
        var operations = new TerrariaOperations(
            game, mods, catalog: null!, operationProgress: null);

        var result = await operations.ExecuteAsync(
            "terraria.status", new TerrariaStatusInput(), new NoContext(), default);

        result.Succeeded.Should().BeTrue();
        result.Fields.Should().Contain(field =>
            field.Label == "Steam session"
            && (field.Value ?? string.Empty).Contains("Last Steam login", StringComparison.Ordinal));
        var status = result.Payload.Should().BeOfType<TerrariaStatus>().Subject;
        status.SteamSession.Known.Should().BeTrue();
        status.SteamSession.AccountName.Should().Be("newer");
        status.SteamOwnership.Known.Should().BeFalse();
    }

    private (TerrariaGame Game, TerrariaMods Mods) Game(bool vanilla, bool tModLoader)
    {
        var root = Path.Combine(_root, "steam");
        Directory.CreateDirectory(Path.Combine(root, "steamapps"));
        if (vanilla)
            WriteApp(root, TerrariaSteam.VanillaAppId, "Terraria");
        if (tModLoader)
            WriteApp(root, TerrariaSteam.TModLoaderAppId, "tModLoader");
        var environment = SteamEnvironment.Discover(
            [TerrariaSteam.VanillaAppId, TerrariaSteam.TModLoaderAppId],
            new SteamDiscoveryOptions(Root: root, Home: _root))!;
        var steam = new SteamClient(environment, new RecordingRunner());
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var mods = new TerrariaMods(layout, environment, steam, catalog: null);
        return (new TerrariaGame(layout, environment, steam, mods), mods);
    }

    private static void WriteApp(string root, uint id, string name)
    {
        Directory.CreateDirectory(Path.Combine(root, "steamapps", "common", name));
        File.WriteAllText(
            Path.Combine(root, "steamapps", $"appmanifest_{id}.acf"),
            $$"""
            "AppState"
            {
                "name" "{{name}}"
                "StateFlags" "4"
                "installdir" "{{name}}"
            }
            """);
    }

    private sealed class RecordingRunner : ISteamCommandRunner
    {
        public Task<SteamCommandResult> RunAsync(SteamCommandSpec spec, CancellationToken ct) =>
            Task.FromResult(new SteamCommandResult(true, 0, string.Empty, string.Empty));
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public Microsoft.Extensions.Logging.ILogger Log { get; } =
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException("no prompt in these tests");
        public IServiceProvider Services { get; } = new NoServices();
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
