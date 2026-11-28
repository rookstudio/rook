using FluentAssertions;
using Re.Eco.Sunrise;

namespace Re.Acceptance.Tests.Product;

/// <summary>Sunrise is a product surface of its own, not a Minecraft alias. These tests drive the
/// shipping command layer over a fake launcher and prove the generic verbs route by the Sunrise
/// kind, including a real kernel-supervised <c>/bin/true</c> Play invocation.</summary>
public sealed class SunriseProductTests
{
    [Fact]
    public async Task ProductionHelpAdvertisesTheSeparateSunriseSurface()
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
    public async Task ListsShowsAndDescribesSunriseInstances()
    {
        await using var launcher = await StartAsync();

        var status = await launcher.RunAsync("sunrise", "status");
        var instances = await launcher.RunAsync("sunrise", "instances");
        var show = await launcher.RunAsync("sunrise", "show", "demo");
        var present = await launcher.RunAsync(
            "present", "demo", "--kind", SunrisePlugin.Kind);
        var contain = await launcher.RunAsync(
            "contain", "demo", "--kind", SunrisePlugin.Kind);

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
        var fake = new FakeSunrise();
        await using var launcher = await StartAsync(fake);

        var preview = await launcher.RunAsync("sunrise", "play", "demo");
        var started = await launcher.RunAsync("sunrise", "play", "demo", "--allow-launch");

        preview.Exit.Should().Be(0, preview.Output);
        preview.Output.Should().Contain("preview").And.Contain("Consent");
        preview.Output.Should().Contain("game binary directly");
        preview.Output.Should().NotContain("sunrise-launcher play");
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
        var fake = new FakeSunrise();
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
        mods.Output.Should().Contain("Zoom").And.Contain("sunrise");
    }

    private static Task<Launcher> StartAsync(FakeSunrise? fake = null)
    {
        fake ??= new FakeSunrise();
        return Launcher.StartAsync(
            Vanilla.Transport(), [Vanilla.Component()],
            sunrise: fake, sunriseGames: fake.Games, sunriseSessions: fake);
    }

    private sealed class FakeSunrise : ISunriseLauncher, ISunriseSessionSource
    {
        public string Executable => "/bin/true";

        public string Home { get; } = Path.Combine(
            Path.GetTempPath(), "re-sunrise-acceptance", Guid.NewGuid().ToString("n"));

        public string GameLog { get; }

        public ISunriseGames Games { get; }

        public FakeSunrise()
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

            Games = new SunriseGameLocator(data, Home);
            Instances =
            [
                new(
                    "sunrise", "Sunrise", "default", Home,
                    null, null, true, null, null, null, 0, null),
                new(
                    "demo", "Demo", "own", Home,
                    null, null, false, null, null, null, 60, null),
            ];
        }

        public Task<SunriseStatus> StatusAsync(CancellationToken ct) =>
            Task.FromResult(new SunriseStatus(
                Executable, "sunrise-launcher test", Instances, Versions, Accounts));

        public Task<IReadOnlyList<SunriseInstance>> InstancesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SunriseInstance>>(Instances);

        public Task<SunriseVersions> VersionsAsync(bool includeAvailable, CancellationToken ct) =>
            Task.FromResult(Versions);

        public Task<SunriseAccounts> AccountsAsync(CancellationToken ct) =>
            Task.FromResult(Accounts);

        public Task<IReadOnlyList<SunriseMod>> ModsAsync(string instanceId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SunriseMod>>(Mods);

        public Task<bool> CanProvideAsync(CancellationToken ct) => Task.FromResult(true);

        public Task<SunriseSession?> GetAsync(CancellationToken ct) =>
            Task.FromResult<SunriseSession?>(
                new SunriseSession("Alex", "uuid-alex", "acceptance-token"));

        private IReadOnlyList<SunriseInstance> Instances { get; }

        private SunriseVersions Versions { get; } = new(
            [new SunriseVersion("v2026.11.01", null, null, true, true, false)],
            "v2026.11.01");

        private SunriseAccounts Accounts { get; } = new(
            [new SunriseAccount("Alex", "uuid-alex", true, "ready", null)],
            true,
            true);

        private IReadOnlyList<SunriseMod> Mods { get; } =
        [
            new("Zoom", "1.2.0", "sunrise", "zoom", "zoom.hmod", null, "mod"),
        ];
    }
}
