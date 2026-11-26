using FluentAssertions;
using Re.Eco.Terraria;
using Re.Module.Terraria;
using Re.Product;
using Re.Steam;

namespace Re.Cli.Tests;

/// <summary>A Steam-only game's capability and install truth must reach readiness without the core
/// naming the game.</summary>
public sealed class TerrariaReadinessTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-readiness", Guid.NewGuid().ToString("n"));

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
    public async Task ReadinessDeclaresNoLauncherInstancesOrAccountsAndASteamHandoff()
    {
        var readiness = Readiness(tmodState: 4, vanillaState: 4);

        var report = await readiness.InspectAsync();

        report.Capabilities.ContributesInstances.Should().BeFalse();
        report.Capabilities.UsesAccounts.Should().BeFalse();
        report.Capabilities.HasMods.Should().BeTrue();
        report.Capabilities.ManagesInstall.Should().BeFalse();
        report.Capabilities.ManagesLaunch.Should().BeFalse();
        report.Capabilities.ExternalStore.Should().Be("steam");
        report.InstallState.Should().Be(LauncherGameInstallState.Installed);
        report.InstallDetail.Should().Be("tModLoader");
        report.InstallEvidence.Should().NotBeNull();
        report.InstallEvidence!.Source.Should().Be("steam-appmanifest");
        report.InstallEvidence.BuildId.Should().Be("26394429");
        report.InstallEvidence.UpdatedAt.Should().Be(
            DateTimeOffset.FromUnixTimeSeconds(1795704300));
    }

    [Fact]
    public async Task ReadinessCarriesAnAsyncSteamInstallStateInsteadOfInventingInstalled()
    {
        var readiness = Readiness(tmodState: 131072);

        var report = await readiness.InspectAsync();

        report.InstallState.Should().Be(LauncherGameInstallState.Installing);
        report.InstallDetail.Should().Be("tModLoader");
        report.Ready.Should().BeFalse();
    }

    [Fact]
    public async Task NoManifestDoesNotClaimAppManifestEvidence()
    {
        var root = Path.Combine(_root, "empty-steam");
        Directory.CreateDirectory(Path.Combine(root, "steamapps"));
        var environment = SteamEnvironment.Discover(
            [105600, 1281930],
            new SteamDiscoveryOptions(Root: root, Home: _root))!;
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "empty-save"));
        var steam = new SteamClient(environment);
        var mods = new TerrariaMods(layout, environment, steam, catalog: null);
        var report = await new TerrariaReadiness(
            new TerrariaGame(layout, environment, steam, mods)).InspectAsync();

        report.InstallState.Should().Be(LauncherGameInstallState.NotInstalled);
        report.InstallEvidence!.Source.Should().Be("steam");
        report.InstallEvidence.BuildId.Should().BeNull();
        report.InstallEvidence.UpdatedAt.Should().BeNull();
    }

    [Fact]
    public async Task MissingSteamIsAnUnavailableStoreNotANotInstalledGame()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var game = new TerrariaGame(
            layout,
            environment: null,
            steam: null,
            mods: new TerrariaMods(layout, environment: null, steam: null, catalog: null));

        var report = await new TerrariaReadiness(game).InspectAsync();

        report.InstallState.Should().Be(LauncherGameInstallState.Unavailable);
        report.InstallDetail.Should().Be("Steam");
        report.InstallEvidence!.Source.Should().Be("steam");
        report.InstallEvidence.BuildId.Should().BeNull();
        report.InstallEvidence.UpdatedAt.Should().BeNull();
        report.Capabilities.ExternalStore.Should().Be("steam");
    }

    private TerrariaReadiness Readiness(int tmodState, int vanillaState = 0)
    {
        var root = Path.Combine(_root, "steam");
        WriteApp(root, 105600, "Terraria", vanillaState);
        WriteApp(root, 1281930, "tModLoader", tmodState);
        var environment = SteamEnvironment.Discover(
            [105600, 1281930],
            new SteamDiscoveryOptions(Root: root, Home: _root))!;
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var steam = new SteamClient(environment);
        var mods = new TerrariaMods(layout, environment, steam, catalog: null);
        return new TerrariaReadiness(new TerrariaGame(layout, environment, steam, mods));
    }

    private static void WriteApp(string root, uint id, string name, int stateFlags)
    {
        var install = Path.Combine(root, "steamapps", "common", name);
        Directory.CreateDirectory(install);
        File.WriteAllText(
            Path.Combine(root, "steamapps", $"appmanifest_{id}.acf"),
            $$"""
            "AppState"
            {
                "name" "{{name}}"
                "StateFlags" "{{stateFlags}}"
                "installdir" "{{name}}"
                "buildid" "26394429"
                "LastUpdated" "1795704300"
            }
            """);
    }
}
