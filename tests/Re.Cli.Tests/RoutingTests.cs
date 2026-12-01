using FluentAssertions;
using Re.Abi;

namespace Re.Cli.Tests;

/// <summary>The dotted id is the path the user types; undeclared groups are synthesized so children are not dropped.</summary>
public class RoutingTests
{
    [Fact]
    public async Task NestedCommand_ReachesItsHandler()
    {
        var harness = await Fixture();

        var captured = await harness.RunAsync(["mod", "enable", "stonecutter"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("stonecutter");
    }

    [Fact]
    public async Task ThreeWordCommand_RoutesThroughSynthesizedAncestors()
    {
        var harness = await Fixture();

        var captured = await harness.RunAsync(["tool", "cache", "clear"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("cleared");
    }

    [Fact]
    public async Task BareGroup_AsksForASubcommand_ExitTwo()
    {
        var harness = await Fixture();

        var captured = await harness.RunAsync(["mod"]);

        captured.Exit.Should().Be(2);
        captured.Error.Should().Contain("requires a subcommand").And.Contain("enable");
        captured.Written.Should().BeEmpty();
    }

    [Fact]
    public async Task Catalog_MountsEverythingWithoutDiagnostics()
    {
        var harness = await Fixture();

        var catalog = await harness.App.Registry.GetCatalogAsync();

        catalog.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Catalog_HoldsOneGroupPerPath_WithItsChildrenUnderIt()
    {
        var harness = await Fixture();

        var catalog = await harness.App.Registry.GetCatalogAsync();

        catalog.Roots.Select(root => root.Name).Should().OnlyHaveUniqueItems();

        catalog.TryGetRoot("mod", out var mod).Should().BeTrue();
        mod!.Children.Select(child => child.Name).Should().Equal("enable");

        catalog.TryGetRoot("tool", out var tool).Should().BeTrue();
        var cache = tool!.Children.Should().ContainSingle().Subject;
        cache.Name.Should().Be("cache");
        cache.Children.Should().ContainSingle().Subject.Name.Should().Be("clear");
    }

    [Fact]
    public async Task RootHelp_ListsAGroupOnce()
    {
        var harness = await Fixture();

        var captured = await harness.RunAsync(["--help"]);

        captured.Exit.Should().Be(0);
        Mentions(captured.Written, "mod").Should().Be(1);
        Mentions(captured.Written, "tool").Should().Be(1);
    }

    [Fact]
    public async Task LaunchHelpExposesConsentAndRoutingOptions()
    {
        var harness = await Fixture();

        var captured = await harness.RunAsync(["launch", "--help"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("rl-test launch")
            .And.Contain("SUBJECT")
            .And.Contain("--allow-launch")
            .And.Contain("--kind=VALUE")
            .And.Contain("--executable=VALUE");
    }

    /// <summary>Help lines starting with the word; two means a synthesis leaked a duplicate.</summary>
    private static int Mentions(string help, string command) => help
        .Split('\n')
        .Count(line => line.TrimStart().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            is [var first, ..] && first == command);

    private static Task<SurfaceFixture.CliHarness> Fixture() => SurfaceFixture.BuildCliAsync(
        SurfaceFixture.ConfigDir(),
        (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
}
