using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Play;
using Re.Cli.App;
using Re.Product;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class PlayStatsCommandTests
{
    [Fact]
    public async Task SummaryReadsTheDurableLedgerAsFieldsAndPayload()
    {
        var store = new InMemoryStore();
        var stats = new PlayStatsService(store);
        await stats.BeginAsync(new PlaySessionStart(
            "eco:forest", "Forest", SessionId: "forest-1",
            InstanceId: "main", InstanceName: "Main"));
        await stats.FinishAsync("forest-1", new PlaySessionFinish(
            PlaySessionStates.Exited,
            Duration: TimeSpan.FromMinutes(90),
            Started: true,
            Successful: true));
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (PlayStatsProductPlugin.Id, new PlayStatsProductPlugin(stats, stats), TrustLevel.Trusted));

        var run = await harness.RunAsync(["stats", "summary"]);
        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Total").And.Contain("1h 30m").And.Contain("Forest");

        var json = await harness.RunAsync(["--json", "stats", "summary"]);
        json.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(json.Written.Trim());
        document.RootElement.GetProperty("data").GetProperty("payload")
            .GetProperty("totalSeconds").GetInt64().Should().Be(5400);
    }

    [Fact]
    public async Task CurrentAndClearUseTheSameLedger()
    {
        var store = new InMemoryStore();
        var stats = new PlayStatsService(store);
        await stats.BeginAsync(new PlaySessionStart(
            "eco:ocean", "Ocean", SessionId: "ocean-1"));
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (PlayStatsProductPlugin.Id, new PlayStatsProductPlugin(stats, stats), TrustLevel.Trusted));

        var current = await harness.RunAsync(["stats", "current"]);
        current.Exit.Should().Be(0);
        current.Written.Should().Contain("Ocean");

        var cleared = await harness.RunAsync(["stats", "clear", "--yes"]);
        cleared.Exit.Should().Be(0);
        (await stats.RunningAsync()).Should().BeEmpty();
        (await stats.ListGamesAsync()).Should().BeEmpty();
    }
}
