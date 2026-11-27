using FluentAssertions;
using Re.Eco.Terraria;
using Re.Steam;

namespace Re.Live.Tests;

/// <summary>Opt-in proof that a real Steam installation produces a bounded Terraria snapshot:
/// discovery, manifest state and the mods directory are read without launching Steam.</summary>
public sealed class TerrariaLiveTests
{
    [Fact]
    [Trait("Category", "Live")]
    [Trait("Dependency", "Steam")]
    public async Task StatusReadsTheHostSteamInstallWithoutLaunchingIt()
    {
        var environment = SteamEnvironment.Discover(
            [TerrariaSteam.VanillaAppId, TerrariaSteam.TModLoaderAppId]);
        environment.Should().NotBeNull("this live case requires a Steam installation");

        var layout = TerrariaLayout.Discover();
        var mods = new TerrariaMods(
            layout,
            environment,
            new SteamClient(environment!),
            catalog: null,
            isGameRunning: () => false);
        var discovery = new SteamDiscoveryReport(
            environment!.Root,
            environment.SearchedRoots,
            environment.Libraries.Select(library => library.Root).ToArray(),
            environment.DiscoveryDetail);
        var game = new TerrariaGame(
            layout, environment, new SteamClient(environment), mods, discovery);

        var status = await game.StatusAsync(default);

        status.SteamFound.Should().BeTrue();
        status.SteamRoot.Should().Be(environment!.Root);
        status.Discovery.Should().NotBeNull();
        status.Discovery!.Detail.Should().Contain(environment.Root);
        status.Vanilla.AppId.Should().Be(TerrariaSteam.VanillaAppId);
        status.TModLoader.AppId.Should().Be(TerrariaSteam.TModLoaderAppId);
    }
}
