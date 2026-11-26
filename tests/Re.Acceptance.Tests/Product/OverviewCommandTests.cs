using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Host;
using Re.Product;
using Re.Testing;
using Respect.CommandLine;
using Spectre.Console;

namespace Re.Acceptance.Tests.Product;

/// <summary>The single read a GUI starts from: every game's readiness and instances plus the account
/// picker, without the surface combining several commands itself.</summary>
public sealed class OverviewCommandTests
{
    [Fact]
    public async Task JsonOverviewCarriesGamesInstancesAndAccountsInOnePayload()
    {
        var run = await RunAsync([new FakeGame()], []);

        run.Exit.Should().Be(0, run.Output + run.Error);
        using var document = JsonDocument.Parse(run.Output.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("schemaVersion").GetInt32().Should().Be(LauncherContract.Version);
        var payload = data.GetProperty("payload");
        payload.GetProperty("accounts").GetArrayLength().Should().Be(0);
        payload.GetProperty("selectedAccountId").ValueKind.Should().Be(JsonValueKind.Null);
        var games = payload.GetProperty("games");
        games.GetArrayLength().Should().Be(1);
        var snapshot = games[0];
        snapshot.GetProperty("id").GetString().Should().Be("eco:test");
        snapshot.GetProperty("ready").GetBoolean().Should().BeTrue();
        snapshot.GetProperty("selectedInstanceId").GetString().Should().Be("main");
        snapshot.GetProperty("instances")[0].GetProperty("id").GetString().Should().Be("main");
        snapshot.GetProperty("instances")[0].GetProperty("selected").GetBoolean().Should().BeTrue();
        snapshot.GetProperty("instances")[0].GetProperty("loader").ValueKind
            .Should().Be(JsonValueKind.Null);
        var capabilities = snapshot.GetProperty("capabilities");
        capabilities.GetProperty("contributesInstances").GetBoolean().Should().BeTrue();
        capabilities.GetProperty("usesAccounts").GetBoolean().Should().BeTrue();
        capabilities.GetProperty("managesInstall").GetBoolean().Should().BeTrue();
        capabilities.GetProperty("managesLaunch").GetBoolean().Should().BeTrue();
        capabilities.GetProperty("externalStore").ValueKind.Should().Be(JsonValueKind.Null);
        snapshot.GetProperty("installState").GetString()
            .Should().Be(LauncherGameInstallState.Installed);
    }

    [Fact]
    public async Task OneBrokenGameStillReturnsTheOtherSnapshot()
    {
        var run = await RunAsync([new BrokenGame(), new FakeGame()], []);

        run.Exit.Should().Be(0, run.Output + run.Error);
        using var document = JsonDocument.Parse(run.Output.Trim());
        var games = document.RootElement.GetProperty("data").GetProperty("payload")
            .GetProperty("games");
        games[0].GetProperty("ready").GetBoolean().Should().BeFalse();
        games[0].GetProperty("summary").GetString().Should().Contain("inspection failed");
        games[1].GetProperty("ready").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task AReadinessOnlyGameStillAppearsWithoutAnInstanceList()
    {
        var run = await RunAsync(
            [],
            [new ReadinessOnlyGame()]);

        run.Exit.Should().Be(0, run.Output + run.Error);
        using var document = JsonDocument.Parse(run.Output.Trim());
        var game = document.RootElement.GetProperty("data").GetProperty("payload")
            .GetProperty("games")[0];
        game.GetProperty("id").GetString().Should().Be("eco:sunrise");
        game.GetProperty("ready").GetBoolean().Should().BeFalse();
        game.GetProperty("next").GetString().Should().Be("rl sunrise setup");
        game.GetProperty("instances").GetArrayLength().Should().Be(0);
        game.GetProperty("capabilities").GetProperty("contributesInstances").GetBoolean()
            .Should().BeFalse();
        game.GetProperty("capabilities").GetProperty("externalStore").GetString().Should().Be("steam");
        game.GetProperty("installState").GetString()
            .Should().Be(LauncherGameInstallState.NotInstalled);
        game.GetProperty("installDetail").GetString().Should().Be("tModLoader");
        var evidence = game.GetProperty("installEvidence");
        evidence.GetProperty("source").GetString().Should().Be("steam");
        evidence.GetProperty("buildId").GetString().Should().Be("1");
        evidence.GetProperty("updatedAt").GetString().Should().Be("2026-11-20T12:00:00+00:00");
    }

    private static async Task<Run> RunAsync(
        IReadOnlyList<ILauncherGame> games,
        IReadOnlyList<IEcosystemReadiness> readiness)
    {
        var host = new PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(
            Re.Cli.App.OverviewProductPlugin.Id,
            new Re.Cli.App.OverviewProductPlugin(games, readiness, accounts: null),
            TrustLevel.Trusted);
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
        var previous = AnsiConsole.Console;
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
        });
        try
        {
            var exit = await app.RunAsync(["--json", "overview"]);
            return new Run(exit, output.ToString(), error.ToString());
        }
        finally
        {
            AnsiConsole.Console = previous;
        }
    }

    private sealed class FakeGame : ILauncherGame
    {
        public string Id => "eco:test";
        public string DisplayName => "Test Game";

        public Task<LauncherGameState> InspectGameAsync(CancellationToken ct = default) =>
            Task.FromResult(new LauncherGameState(
                Id,
                DisplayName,
                Ready: true,
                Summary: "ready to play",
                Next: "rl test play",
                Steps: [new LauncherStepView("Launch", true, null)],
                SelectedAccountId: "offline:alex",
                SelectedInstanceId: "main",
                Instances:
                [
                    new LauncherInstanceView(
                        "main",
                        "Main",
                        Id,
                        "1.20.1",
                        Loader: null,
                        Selected: true,
                        Installed: true,
                        PendingInstall: false,
                        AccountId: "offline:alex",
                        new LauncherJavaView("Automatic", null, null),
                        new LauncherLaunchView(
                            512,
                            4096,
                            new LauncherWindowView(854, 480, false),
                            new LauncherServerView(null, null),
                            [],
                            new Dictionary<string, string>(),
                            null,
                            null)),
                ])
            {
                Capabilities = new LauncherGameCapabilities
                {
                    ContributesInstances = true,
                    UsesAccounts = true,
                    HasMods = true,
                    ManagesInstall = true,
                    ManagesLaunch = true,
                },
                InstallState = LauncherGameInstallState.Installed,
            });
    }

    private sealed class ReadinessOnlyGame : IEcosystemReadiness
    {
        public string Id => "eco:sunrise";
        public string DisplayName => "Sunrise";

        public Task<EcosystemReadinessReport> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new EcosystemReadinessReport(
                Id,
                DisplayName,
                Ready: false,
                Summary: "No build installed",
                Steps: [new ReadinessStep("Build", false, "rl sunrise setup")])
            {
                Capabilities = new LauncherGameCapabilities
                {
                    HasMods = true,
                    ExternalStore = "steam",
                },
                InstallState = LauncherGameInstallState.NotInstalled,
                InstallDetail = "tModLoader",
                InstallEvidence = new LauncherGameInstallEvidence(
                    "steam", "1", DateTimeOffset.Parse("2026-11-20T12:00:00+00:00")),
            });
    }

    private sealed class BrokenGame : ILauncherGame
    {
        public string Id => "eco:broken";
        public string DisplayName => "Broken Game";

        public Task<LauncherGameState> InspectGameAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("store is unreadable");
    }

    private sealed record Run(int Exit, string Output, string Error);
}
