using FluentAssertions;
using Re.Steam;

namespace Re.Eco.Terraria.Tests;

public sealed class TerrariaGameTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-tests", Guid.NewGuid().ToString("n"));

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
    public async Task PlayIsAPreviewUntilLaunchIsAllowed()
    {
        var game = Game(tmodLoader: true, terraria: true);
        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: false, null, default);

        result.Preview.Should().BeTrue();
        result.Accepted.Should().BeFalse();
        result.InstallCommand.Should().Be(
            "rl terraria play --edition tmodloader --allow-launch");
    }

    [Fact]
    public async Task PlayAsksSteamOnlyWhenBothAppsAreInstalled()
    {
        var (game, runner) = GameWithRunner(tmodLoader: true, terraria: true);
        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, null, default);

        result.Accepted.Should().BeTrue();
        runner.Requests.Should().ContainSingle()
            .Which.Arguments.Should().ContainInOrder("-applaunch", "1281930");
    }

    [Fact]
    public async Task TModLoaderWithoutVanillaIsRefusedWithTheInstallCommand()
    {
        var game = Game(tmodLoader: true, terraria: false);
        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, null, default);

        result.Accepted.Should().BeFalse();
        result.Error.Should().Contain("vanilla Terraria");
        result.InstallCommand.Should().Be(
            "rl terraria install --edition tmodloader --allow-launch");
    }

    [Fact]
    public async Task InstallIsAPreviewWithoutConsent()
    {
        var game = Game(tmodLoader: false, terraria: false);
        var result = await game.InstallAsync(
            TerrariaEdition.TModLoader, allowLaunch: false, default);

        result.Preview.Should().BeTrue();
        result.InstallCommand.Should().Be(
            "rl terraria install --edition tmodloader --allow-launch");
    }

    [Fact]
    public async Task StatusExposesTheSteamInstallState()
    {
        var game = Game(tmodLoader: true, terraria: true);
        var status = await game.StatusAsync(default);

        status.TModLoader.InstallState.Should().Be(SteamInstallState.Installed);
        status.TModLoader.StateFlags.Should().Be(4);
        status.Vanilla.InstallState.Should().Be(SteamInstallState.Installed);
        status.Vanilla.StateFlags.Should().Be(4);
        status.ReadyToPlay.Should().BeTrue();
        status.SteamClient.Running.Should().BeFalse();
        status.SteamClient.Detail.Should().Contain("no pid file");
        status.SteamOwnership.Known.Should().BeFalse();
        status.SteamOwnership.Owned.Should().BeFalse();
    }

    [Fact]
    public async Task StatusReportsNotInstalledWhenTheManifestIsAbsent()
    {
        var game = Game(tmodLoader: false, terraria: true);
        var status = await game.StatusAsync(default);

        status.TModLoader.InstallState.Should().Be(SteamInstallState.NotInstalled);
        status.TModLoader.StateFlags.Should().Be(0);
        status.TModLoader.Installed.Should().BeFalse();
        status.Vanilla.InstallState.Should().Be(SteamInstallState.Installed);
    }

    [Fact]
    public async Task StatusReportsUnavailableWhenSteamIsAbsent()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var game = new TerrariaGame(
            layout,
            environment: null,
            steam: null,
            mods: new TerrariaMods(layout, environment: null, steam: null, catalog: null));

        var status = await game.StatusAsync(default);

        status.SteamFound.Should().BeFalse();
        status.Vanilla.InstallState.Should().Be(SteamInstallState.Unavailable);
        status.TModLoader.InstallState.Should().Be(SteamInstallState.Unavailable);
        status.ReadyToPlay.Should().BeFalse();
    }

    private TerrariaGame Game(bool tmodLoader, bool terraria) =>
        GameWithRunner(tmodLoader, terraria).Game;

    private (TerrariaGame Game, RecordingRunner Runner) GameWithRunner(
        bool tmodLoader,
        bool terraria)
    {
        var root = Path.Combine(_root, "steam");
        Directory.CreateDirectory(Path.Combine(root, "steamapps"));
        if (terraria)
            WriteApp(root, 105600, "Terraria");
        if (tmodLoader)
            WriteApp(root, 1281930, "tModLoader");
        var environment = SteamEnvironment.Discover(
            [105600, 1281930],
            new SteamDiscoveryOptions(Root: root, Home: _root))!;
        var runner = new RecordingRunner();
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var mods = new TerrariaMods(
            layout, environment, new SteamClient(environment, runner), catalog: null);
        return (
            new TerrariaGame(layout, environment, new SteamClient(environment, runner), mods),
            runner);
    }

    private static void WriteApp(string root, uint id, string name)
    {
        var install = Path.Combine(root, "steamapps", "common", name);
        Directory.CreateDirectory(install);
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
        public List<SteamCommandSpec> Requests { get; } = [];

        public Task<SteamCommandResult> RunAsync(SteamCommandSpec spec, CancellationToken ct)
        {
            Requests.Add(spec);
            return Task.FromResult(new SteamCommandResult(true, 0, string.Empty, string.Empty));
        }
    }
}
