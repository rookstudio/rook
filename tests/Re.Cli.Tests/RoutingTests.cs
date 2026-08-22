using FluentAssertions;
using Re.Abi;

namespace Re.Cli.Tests;

/// <summary>Mounting: the dotted path in a command's declared id is the path the user types, and
/// the groups no plugin declared are synthesized so their children are not dropped. Every one of
/// these fails as a stderr diagnostic and a missing command rather than as a crash, which is why
/// they are asserted against the catalog and not only against exit codes.</summary>
public class RoutingTests
{
    [Fact]
    public async Task NestedCommand_ReachesItsHandler()
    {
        var harness = await Fixture();

        var captured = await SurfaceFixture.CaptureAsync(
            () => harness.App.RunAsync(["mod", "enable", "stonecutter"]));

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("stonecutter");
    }

    [Fact]
    public async Task ThreeWordCommand_RoutesThroughSynthesizedAncestors()
    {
        var harness = await Fixture();

        var captured = await SurfaceFixture.CaptureAsync(
            () => harness.App.RunAsync(["tool", "cache", "clear"]));

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("cleared");
    }

    [Fact]
    public async Task BareGroup_AsksForASubcommand_ExitTwo()
    {
        var harness = await Fixture();

        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["mod"]));

        captured.Exit.Should().Be(2);
        captured.Error.Should().Contain("requires a subcommand");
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

        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["--help"]));

        captured.Exit.Should().Be(0);
        Mentions(captured.Written, "mod").Should().Be(1);
        Mentions(captured.Written, "tool").Should().Be(1);
    }

    /// <summary>How many help lines start with the given command word — one listing means the group
    /// was placed once, two means a per-plugin synthesis leaked a second copy.</summary>
    private static int Mentions(string help, string command) => help
        .Split('\n')
        .Count(line => line.TrimStart().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            is [var first, ..] && first == command);

    private static Task<SurfaceFixture.CliHarness> Fixture() => SurfaceFixture.BuildCliAsync(
        SurfaceFixture.ConfigDir(),
        (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
}
