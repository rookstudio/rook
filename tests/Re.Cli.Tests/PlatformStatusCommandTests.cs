using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli.Commands;
using Re.Host;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>The platform-wide first-run surface: it aggregates the readiness reports games
/// contribute and names the next command, without the core naming a game.</summary>
public sealed class PlatformStatusCommandTests
{
    [Fact]
    public async Task Status_WithNoReadiness_ReportsNoGameModulesInstalled()
    {
        var harness = await BuildAsync([]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("no game modules installed")
            .And.Contain("rl module install <package>")
            .And.Contain("Install a game package")
            .And.NotContain("with 'rl module install");
    }

    [Fact]
    public async Task Status_AggregatesReadyAndUnreadyEcosystems()
    {
        var harness = await BuildAsync(
        [
            Readiness(
                "eco:forest",
                "Forest",
                ready: true,
                "all set",
                new ReadinessStep("Account", true, "rl account login"),
                new ReadinessStep("Java", true, "rl java install")),
            Readiness(
                "eco:ocean",
                "Ocean",
                ready: false,
                "account still missing",
                new ReadinessStep("Account", false, "rl account login")),
        ]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Forest")
            .And.Contain("Ocean")
            .And.Contain("all set")
            .And.Contain("account still missing")
            .And.Contain("not ready")
            .And.Contain("rl account login")
            .And.Contain("rl java install");
        run.Written.Should().Contain("Needs attention (1)").And.Contain("Ready (1)")
            .And.Contain("2 of 2 complete").And.Contain("0 of 1 complete");
        run.Written.IndexOf("Ocean", StringComparison.Ordinal).Should()
            .BeLessThan(run.Written.IndexOf("Forest", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Status_JsonCarriesTheFourColumnsPerEcosystem()
    {
        var harness = await BuildAsync(
        [
            Readiness(
                "eco:forest",
                "Forest",
                ready: true,
                "all set",
                new ReadinessStep("Account", true, "rl account login")),
            Readiness(
                "eco:ocean",
                "Ocean",
                ready: false,
                "account still missing",
                new ReadinessStep("Account", false, "rl account login")),
        ]);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        data.GetProperty("schemaVersion").GetInt32().Should().Be(LauncherContract.Version);
        var payload = data.GetProperty("payload");
        var games = payload.GetProperty("games").EnumerateArray().ToArray();
        games.Select(game => game.GetProperty("id").GetString()).Should()
            .Equal("eco:forest", "eco:ocean");
        games[1].GetProperty("next").GetString().Should().Be("rl account login");
        games[1].GetProperty("steps").EnumerateArray().Single()
            .GetProperty("done").GetBoolean().Should().BeFalse();
        var fields = data.GetProperty("fields").EnumerateArray()
            .Select(field => (field.GetProperty("label").GetString(), field.GetProperty("value").GetString()))
            .ToArray();

        fields.Should().Equal(
            ("Ecosystem", "Forest"),
            ("Ready", "ready"),
            ("Summary", "all set"),
            ("Next", "rl account login"),
            ("Ecosystem", "Ocean"),
            ("Ready", "not ready"),
            ("Summary", "account still missing"),
            ("Next", "rl account login"));
    }

    [Fact]
    public async Task Status_CarriesALauncherGamesLocalImage()
    {
        var image = new ImageRef(ImageRole.Emblem, "/tmp/game.png");
        var harness = await BuildAsync([], [new FakeLauncherGame(image)]);

        var run = await harness.RunAsync(["--json", "status"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var game = document.RootElement.GetProperty("data")
            .GetProperty("payload").GetProperty("games")[0];
        game.GetProperty("image").GetProperty("source").GetString().Should().Be("/tmp/game.png");
        game.GetProperty("image").GetProperty("role").GetString().Should().Be("Emblem");
    }

    [Fact]
    public async Task Status_IncludesLauncherGamesWithoutReadiness()
    {
        var harness = await BuildAsync([], [new FakeLauncherGame()]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Alone").And.Contain("rl alone setup");
    }

    [Fact]
    public async Task Status_OneBrokenReadinessDoesNotHideTheOthers()
    {
        var harness = await BuildAsync(
        [
            new ThrowingReadiness("eco:broken", "Broken"),
            Readiness(
                "eco:forest",
                "Forest",
                ready: false,
                "account still missing",
                new ReadinessStep("Account", false, "rl account login")),
        ]);

        var run = await harness.RunAsync(["status"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Broken")
            .And.Contain("inspection failed")
            .And.Contain("Forest")
            .And.Contain("rl account login");
    }

    [Fact]
    public void Next_PrefersTheReportSuppliedCommand()
    {
        var report = new EcosystemReadinessReport(
            "eco:forest", "Forest", Ready: false, "not ready",
            [new ReadinessStep("Account", false, "rl account login")],
            Next: "rl forest play");

        PlatformStatusCommand.Next(report).Should().Be("rl forest play");
    }

    [Fact]
    public void Next_IsTheFirstUndoneStepThatNamesACommand()
    {
        var report = Report(
            "eco:forest",
            "Forest",
            ready: false,
            "two steps left",
            new ReadinessStep("Account", true, "rl account login"),
            new ReadinessStep("Java", false, null),
            new ReadinessStep("Mods", false, "rl mods add"),
            new ReadinessStep("Instance", false, "rl instance create"));

        PlatformStatusCommand.Next(report).Should().Be("rl mods add");
    }

    [Fact]
    public void Next_ForAReadyEcosystem_IsTheLastStepThatNamesACommand()
    {
        var report = Report(
            "eco:forest",
            "Forest",
            ready: true,
            "all set",
            new ReadinessStep("Account", true, "rl account login"),
            new ReadinessStep("Java", true, "rl java install"),
            new ReadinessStep("Launch", true, "rl forest launch"));

        PlatformStatusCommand.Next(report).Should().Be("rl forest launch");
    }

    [Fact]
    public void Next_WithNoCommands_IsReady()
    {
        var report = Report(
            "eco:forest",
            "Forest",
            ready: true,
            "all set",
            new ReadinessStep("Account", true, null));

        PlatformStatusCommand.Next(report).Should().Be("ready");
    }

    [Fact]
    public async Task RootHelp_NamesStatusAndItsNewcomerHint()
    {
        var harness = await BuildAsync([]);

        var run = await harness.RunAsync(["--help"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("New here? Run 'rl status'")
            .And.Contain("names the next command for each installed game")
            .And.Contain("Use --json")
            .And.Contain("machine-readable results")
            .And.Contain("status")
            .And.Contain("Show what to do next across installed games");
    }

    [Fact]
    public async Task Catalog_MountsStatusAsARootCommand()
    {
        var harness = await BuildAsync([]);

        var catalog = await harness.App.Registry.GetCatalogAsync();

        catalog.TryGetRoot("status", out var status).Should().BeTrue();
        status!.Name.Should().Be("status");
        catalog.Diagnostics.Should().BeEmpty();
    }

    private static IEcosystemReadiness Readiness(
        string id,
        string displayName,
        bool ready,
        string summary,
        params ReadinessStep[] steps) =>
        new FakeReadiness(Report(id, displayName, ready, summary, steps));

    private static EcosystemReadinessReport Report(
        string id,
        string displayName,
        bool ready,
        string summary,
        params ReadinessStep[] steps) =>
        new(id, displayName, ready, summary, steps);

    private static Task<SurfaceFixture.CliHarness> BuildAsync(
        IReadOnlyList<IEcosystemReadiness> readiness,
        IReadOnlyList<ILauncherGame>? games = null)
    {
        var plugin = new StatusPlugin(readiness, games ?? []);
        return SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (StatusPlugin.Id, plugin, TrustLevel.Trusted));
    }

    private sealed class StatusPlugin(
        IReadOnlyList<IEcosystemReadiness> readiness,
        IReadOnlyList<ILauncherGame> games) : IPlugin
    {
        public static readonly PluginId Id = new("test.platform.status");

        public void Configure(IPluginBuilder builder)
        {
            builder.Export<IReadOnlyList<IEcosystemReadiness>>(_ => readiness);
            builder.Export<IReadOnlyList<ILauncherGame>>(_ => games);
            builder.AddCommand<PlatformStatusCommand, PlatformStatusInput, ProductCommandResult>();
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeLauncherGame(ImageRef? image = null) : ILauncherGame
    {
        public string Id => "eco:alone";

        public string DisplayName => "Alone";

        public Task<LauncherGameState> InspectGameAsync(CancellationToken ct = default) =>
            Task.FromResult(new LauncherGameState(
                Id,
                DisplayName,
                Ready: false,
                "needs setup",
                "rl alone setup",
                [new LauncherStepView("Setup", false, "rl alone setup")],
                SelectedAccountId: null,
                SelectedInstanceId: null,
                Instances: [])
            {
                Image = image,
            });
    }

    private sealed class ThrowingReadiness(string id, string displayName) : IEcosystemReadiness
    {
        public string Id => id;

        public string DisplayName => displayName;

        public Task<EcosystemReadinessReport> InspectAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("probe exploded");
    }

    private sealed class FakeReadiness(EcosystemReadinessReport report) : IEcosystemReadiness
    {
        public string Id => report.EcosystemId;

        public string DisplayName => report.DisplayName;

        public Task<EcosystemReadinessReport> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(report);
    }
}
