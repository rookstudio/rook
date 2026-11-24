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
        var help = await launcher.RunAsync("horizon", "--help");

        root.Output.Should().Contain("horizon");
        help.Output.Should().Contain("status")
            .And.Contain("instances")
            .And.Contain("play")
            .And.Contain("versions")
            .And.Contain("accounts")
            .And.Contain("mods");
    }

    [Fact]
    public async Task ListsShowsAndDescribesHorizonInstances()
    {
        await using var launcher = await StartAsync();

        var status = await launcher.RunAsync("horizon", "status");
        var instances = await launcher.RunAsync("horizon", "instances");
        var show = await launcher.RunAsync("horizon", "show", "demo");
        var present = await launcher.RunAsync(
            "present", "demo", "--kind", HorizonPlugin.Kind);
        var contain = await launcher.RunAsync(
            "contain", "demo", "--kind", HorizonPlugin.Kind);

        status.Exit.Should().Be(0, status.Output);
        status.Output.Should().Contain("Launcher version").And.Contain("horizon-launcher test");
        instances.Exit.Should().Be(0, instances.Output);
        instances.Output.Should().Contain("Demo").And.Contain("demo");
        show.Exit.Should().Be(0, show.Output);
        show.Output.Should().Contain("Home").And.Contain("demo");
        present.Exit.Should().Be(0, present.Output);
        present.Output.Should().Contain("Instance name").And.Contain("Demo");
        contain.Exit.Should().Be(0, contain.Output);
        contain.Output.Should().Contain("horizon-user-saves");
    }

    [Fact]
    public async Task PlayPreviewsAndThenStartsTheApprovedProcess()
    {
        await using var launcher = await StartAsync();

        var preview = await launcher.RunAsync("horizon", "play", "demo");
        var started = await launcher.RunAsync("horizon", "play", "demo", "--allow-launch");

        preview.Exit.Should().Be(0, preview.Output);
        preview.Output.Should().Contain("preview").And.Contain("Consent");
        started.Exit.Should().Be(0, started.Output);
        started.Output.Should().Contain("Started").And.Contain("yes");
    }

    [Fact]
    public async Task ReadsVersionsAccountsAndModsFromTheLauncher()
    {
        await using var launcher = await StartAsync();

        var versions = await launcher.RunAsync("horizon", "versions");
        var accounts = await launcher.RunAsync("horizon", "accounts");
        var mods = await launcher.RunAsync("horizon", "mods", "demo");

        versions.Exit.Should().Be(0, versions.Output);
        versions.Output.Should().Contain("v2026.11.01");
        accounts.Exit.Should().Be(0, accounts.Output);
        accounts.Output.Should().Contain("Alex");
        mods.Exit.Should().Be(0, mods.Output);
        mods.Output.Should().Contain("Zoom").And.Contain("horizon");
    }

    private static Task<Launcher> StartAsync()
    {
        var fake = new FakeHorizon();
        Directory.CreateDirectory(fake.Home);
        return Launcher.StartAsync(
            Vanilla.Transport(), [Vanilla.Component()], horizon: fake);
    }

    private sealed class FakeHorizon : IHorizonLauncher
    {
        public string Executable => "/bin/true";

        public string Home { get; } = Path.Combine(
            Path.GetTempPath(), "re-horizon-acceptance", Guid.NewGuid().ToString("n"));

        public FakeHorizon()
        {
            Instances =
            [
                new(
                    "horizon", "Horizon", "default", Path.GetTempPath(),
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
