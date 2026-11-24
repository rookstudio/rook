using FluentAssertions;
using Re.Eco.Horizon;

namespace Re.Acceptance.Tests.Product;

/// <summary>Horizon is a product surface of its own, not a Minecraft alias. These tests drive the
/// shipping command layer over a fake launcher and prove the generic verbs route by the Horizon
/// kind, including a real kernel-supervised <c>/bin/true</c> Play invocation.</summary>
public sealed class HorizonProductTests
{
    [Fact]
    public async Task ProductionHelpAdvertisesTheSeparateHorizonSurface()
    {
        await using var launcher = await StartAsync();

        var root = await launcher.RunAsync("--help");
        var help = await launcher.RunAsync("sunrise", "--help");

        root.Output.Should().Contain("sunrise");
        help.Output.Should().Contain("status")
            .And.Contain("instances")
            .And.Contain("play")
            .And.Contain("install")
            .And.Contain("prepare")
            .And.Contain("setup")
            .And.Contain("create")
            .And.Contain("select")
            .And.Contain("remove")
            .And.Contain("versions")
            .And.Contain("accounts")
            .And.Contain("mods");
    }

    [Fact]
    public async Task ListsShowsAndDescribesHorizonInstances()
    {
        await using var launcher = await StartAsync();

        var status = await launcher.RunAsync("sunrise", "status");
        var instances = await launcher.RunAsync("sunrise", "instances");
        var show = await launcher.RunAsync("sunrise", "show", "demo");
        var present = await launcher.RunAsync(
            "present", "demo", "--kind", HorizonPlugin.Kind);
        var contain = await launcher.RunAsync(
            "contain", "demo", "--kind", HorizonPlugin.Kind);

        status.Exit.Should().Be(0, status.Output);
        status.Output.Should().Contain("Build").And.Contain("Prepared")
            .And.Contain("Sunrise");
        instances.Exit.Should().Be(0, instances.Output);
        instances.Output.Should().Contain("Demo").And.Contain("demo");
        show.Exit.Should().Be(0, show.Output);
        show.Output.Should().Contain("Home").And.Contain("demo");
        present.Exit.Should().Be(0, present.Output);
        present.Output.Should().Contain("Instance name").And.Contain("Demo");
        contain.Exit.Should().Be(0, contain.Output);
        contain.Output.Should().Contain("sunrise-user-saves");
    }

    [Fact]
    public async Task PlayPreviewsAndThenStartsTheGameBinaryDirectly()
    {
        var fake = new FakeHorizon();
        await using var launcher = await StartAsync(fake);

        var preview = await launcher.RunAsync("sunrise", "play", "demo");
        var started = await launcher.RunAsync("sunrise", "play", "demo", "--allow-launch");

        preview.Exit.Should().Be(0, preview.Output);
        preview.Output.Should().Contain("preview").And.Contain("Consent");
        preview.Output.Should().Contain("game binary directly");
        preview.Output.Should().NotContain("horizon-launcher play");
        started.Exit.Should().Be(0, started.Output);
        started.Output.Should().Contain("Started").And.Contain("yes");
        File.Exists(fake.GameLog).Should().BeTrue(
            "the kernel must have started the installed game binary, not the launcher");
        var log = await File.ReadAllTextAsync(fake.GameLog);
        log.Should().Contain("--resources");
        log.Should().Contain(fake.Home);
    }

    [Fact]
    public async Task PlayStartsAnOfflineProfileWithoutASession()
    {
        var fake = new FakeHorizon();
        await using var launcher = await StartAsync(fake);

        var started = await launcher.RunAsync(
            "sunrise", "play", "demo", "--offline", "--username", "OfflineAlex",
            "--allow-launch");

        started.Exit.Should().Be(0, started.Output);
        started.Output.Should().Contain("Started").And.Contain("yes");
        started.Output.Should().Contain("Offline");
        var log = await File.ReadAllTextAsync(fake.GameLog);
        log.Should().NotContain("sessions/");
    }

    [Fact]
    public async Task ReadsVersionsAccountsAndModsFromTheLauncher()
    {
        await using var launcher = await StartAsync();

        var versions = await launcher.RunAsync("sunrise", "versions");
        var accounts = await launcher.RunAsync("sunrise", "accounts");
        var mods = await launcher.RunAsync("sunrise", "mods", "demo");

        versions.Exit.Should().Be(0, versions.Output);
        versions.Output.Should().Contain("v2026.11.01");
        accounts.Exit.Should().Be(0, accounts.Output);
        accounts.Output.Should().Contain("selected online account with a Mojang session");
        mods.Exit.Should().Be(0, mods.Output);
        mods.Output.Should().Contain("Zoom").And.Contain("horizon");
    }

    private static Task<Launcher> StartAsync(FakeHorizon? fake = null)
    {
        fake ??= new FakeHorizon();
        return Launcher.StartAsync(
            Vanilla.Transport(), [Vanilla.Component()],
            horizon: fake, horizonGames: fake.Games, horizonSessions: fake);
    }

    private sealed class FakeHorizon : IHorizonLauncher, IHorizonSessionSource
    {
        public string Executable => "/bin/true";

        public string Home { get; } = Path.Combine(
            Path.GetTempPath(), "re-horizon-acceptance", Guid.NewGuid().ToString("n"));

        public string GameLog { get; }

        public IHorizonGames Games { get; }

        public FakeHorizon()
        {
            Directory.CreateDirectory(Home);
            var data = Path.Combine(Home, "launcher");
            var version = Path.Combine(data, "versions", "v2026.11.01");
            var resources = Path.Combine(
                version, ".local", "sunrise-client", "26.3");
            Directory.CreateDirectory(resources);
            Directory.CreateDirectory(Path.Combine(Home, "sessions"));
            File.WriteAllText(Path.Combine(version, ".installed"), string.Empty);
            File.WriteAllText(
                Path.Combine(version, "research-lock.json"),
                """{"minecraft":{"version":"26.3"}}""");
            File.WriteAllText(
                Path.Combine(resources, "sunrise-resources.json"),
                "{}");

            GameLog = Path.Combine(Home, "game.log");
            var executable = Path.Combine(version, "sunrise-client");
            File.WriteAllText(
                executable,
                "#!/bin/sh\n"
                + $"printf '%s\\n' \"$*\" > '{GameLog}'\n"
                + $"printf '%s\\n' \"$SUNRISE_HOME\" >> '{GameLog}'\n"
                + $"printf '%s\\n' \"$SUNRISE_SESSION_FILE\" >> '{GameLog}'\n"
                + "exit 0\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    executable,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            Games = new HorizonGameLocator(data, Home);
            Instances =
            [
                new(
                    "horizon", "Horizon", "default", Home,
                    null, null, true, null, null, null, 0, null),
                new(
                    "demo", "Demo", "own", Home,
                    null, null, false, null, null, null, 60, null),
            ];
        }

        public Task<HorizonStatus> StatusAsync(CancellationToken ct) =>
            Task.FromResult(new HorizonStatus(
                Executable, "horizon-launcher test", Instances, Versions, Accounts));

        public Task<IReadOnlyList<HorizonInstance>> InstancesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<HorizonInstance>>(Instances);

        public Task<HorizonVersions> VersionsAsync(bool includeAvailable, CancellationToken ct) =>
            Task.FromResult(Versions);

        public Task<HorizonAccounts> AccountsAsync(CancellationToken ct) =>
            Task.FromResult(Accounts);

        public Task<IReadOnlyList<HorizonMod>> ModsAsync(string instanceId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<HorizonMod>>(Mods);

        public Task<bool> CanProvideAsync(CancellationToken ct) => Task.FromResult(true);

        public Task<HorizonSession?> GetAsync(CancellationToken ct) =>
            Task.FromResult<HorizonSession?>(
                new HorizonSession("Alex", "uuid-alex", "acceptance-token"));

        private IReadOnlyList<HorizonInstance> Instances { get; }

        private HorizonVersions Versions { get; } = new(
            [new HorizonVersion("v2026.11.01", null, null, true, true, false)],
            "v2026.11.01");

        private HorizonAccounts Accounts { get; } = new(
            [new HorizonAccount("Alex", "uuid-alex", true, "ready", null)],
            true,
            true);

        private IReadOnlyList<HorizonMod> Mods { get; } =
        [
            new("Zoom", "1.2.0", "horizon", "zoom", "zoom.hmod", null, "mod"),
        ];
    }
}
