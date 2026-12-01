using FluentAssertions;
using Re.Abi;
using Re.Cli.App;
using Re.Application;
using Re.Product;
using Respect.CommandLine;

namespace Re.Cli.Tests;

public sealed class LauncherGuideTests
{
    [Fact]
    public async Task HomeShowsInstalledRootsAndLinksToTheFullDirectory()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        var games = new HashSet<string> { "mod" };
        await LauncherGuide.ShowAsync(harness.App, [], games);
        harness.Output.ToString().Should().Contain("Installed games")
            .And.Contain("rl mod").And.Contain("rl --help").And.NotContain("rl plugin");

        harness.Output.GetStringBuilder().Clear();
        await LauncherGuide.ShowAsync(harness.App, ["--help", "--no-color"], games);
        harness.Output.ToString().Should().Contain("rl plugin").And.Contain("rl --json")
            .And.NotContain("\u001b");
    }

    [Fact]
    public async Task CatalogWarningKeepsTheCustomHomePage()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        // Same root name under two sources: a catalog warning, not a failed admission.
        harness.App.Registry.Register(new CommandContribution
            { SourceId = "fixture-a", Descriptor = new() { Id = new("fixture.one"), Name = "mod", Summary = "First" } });
        harness.App.Registry.Register(new CommandContribution
            { SourceId = "fixture-b", Descriptor = new() { Id = new("fixture.two"), Name = "mod", Summary = "Second" } });

        await LauncherGuide.ShowAsync(harness.App, [], new HashSet<string> { "mod" });
        harness.Output.ToString().Should().Contain("Rook Launcher").And.Contain("mod").And.NotContain("USAGE");
    }

    [Fact]
    public void RedirectedProgressPrintsTheFinalOutcomeAfterAQueuedOperation()
    {
        using var writer = new StringWriter { NewLine = "\n" };
        var progress = new ConsoleOperationProgress(writer, live: false);
        var queued = new OperationProgress("task", OperationStatus.Pending, null, "Download", 0, 0, 0, 0, 0);
        progress.Report(queued);
        progress.Report(queued with { Status = OperationStatus.Running, Fraction = 0.5 });
        writer.ToString().Should().BeEmpty();

        progress.Report(queued with { Status = OperationStatus.Failed });
        writer.ToString().Should().Contain("Failed").And.Contain("Download").And.NotContain("\r");
    }
}
