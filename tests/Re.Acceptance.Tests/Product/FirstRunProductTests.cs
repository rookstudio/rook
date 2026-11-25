using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Eco.Minecraft.Instances;
using Re.Module.Accounts;
using Re.Product;
using Re.Testing;
using CliApp = Re.Cli.App;

namespace Re.Acceptance.Tests.Product;

/// <summary>The first-run claim: a fresh launcher can be understood from its own status panel, and
/// the guided play command either reaches a launch or refuses with the exact command that does.
/// Everything here runs over the shipping product plugins and a substituted transport.</summary>
public sealed class FirstRunProductTests
{
    [Fact]
    public async Task FreshStatusShowsTheFullNextCommandWithoutCrashing()
    {
        await using var rl = await Launcher.StartAsync();

        var status = await rl.RunAsync("minecraft", "status");

        status.Exit.Should().Be(0, status.Output + status.Error);
        status.Output.Should().Contain("Next")
            .And.Contain("rl minecraft play")
            .And.Contain("Installed")
            .And.Contain("Instances");
    }

    [Fact]
    public async Task NonInteractivePlayWithoutConsentFailsWithTheExactRerunCommand()
    {
        await using var rl = await Launcher.StartAsync();

        var play = await rl.RunAsync(
            "minecraft", "play", "--game-version", Vanilla.Version,
            "--offline-name", "Play_User");

        play.Exit.Should().Be(1, play.Output + play.Error);
        play.Output.Should().Contain("Downloads need consent")
            .And.Contain("rl minecraft play main --allow-sources all --allow-launch");
    }

    [Fact]
    public async Task NonInteractivePlayWithoutLaunchConsentInstallsThenNamesTheLaunchCommand()
    {
        await using var rl = await Launcher.StartAsync();

        var first = await rl.RunAsync(
            "minecraft", "play", "--game-version", Vanilla.Version,
            "--offline-name", "Play_User", "--allow-sources", "all");

        first.Exit.Should().Be(1, first.Output + first.Error);
        first.Output.Should().Contain("Starting the game needs consent")
            .And.Contain("rl minecraft play main --allow-launch");

        var launched = await rl.RunAsync(
            "minecraft", "play", "--offline-name", "Play_User", "--allow-launch");

        launched.Exit.Should().Be(0, launched.Output + launched.Error);
        launched.Output.Should().Contain("Launch")
            .And.Contain("started");
        rl.Java.Ran.Should().BeTrue();
    }

    [Fact]
    public async Task NonInteractivePlayWithNothingFailsWithoutPromptingOrHanging()
    {
        await using var rl = await Launcher.StartAsync();

        var play = await rl.RunAsync("minecraft", "play", "--game-version", Vanilla.Version);

        play.Exit.Should().Be(1, play.Output + play.Error);
        play.Output.Should().Contain("Downloads need consent")
            .And.Contain("--allow-sources all");
    }

    [Fact]
    public async Task PlayYesCreatesAnOfflineAccountAndMainInstanceInstallsAndLaunches()
    {
        await using var rl = await Launcher.StartAsync();

        var play = await rl.RunAsync(
            "minecraft", "play", "--offline-name", "Play_User", "--yes");

        play.Exit.Should().Be(0, play.Output + play.Error);
        play.Output.Should().Contain("Account")
            .And.Contain("offline:play_user")
            .And.Contain("Instance")
            .And.Contain("main")
            .And.Contain("Minecraft")
            .And.Contain(Vanilla.Version)
            .And.Contain("Install")
            .And.Contain("Launch")
            .And.Contain("started");
        rl.Java.Ran.Should().BeTrue();

        var status = await rl.RunAsync("minecraft", "status");
        status.Exit.Should().Be(0, status.Output + status.Error);
        status.Output.Should().Contain("Installed")
            .And.Contain("rl minecraft instance launch main --allow-launch");
    }

    [Fact]
    public async Task MissingInstanceAndMissingAccountNameTheExactNextCommand()
    {
        await using var rl = await Launcher.StartAsync();

        var show = await rl.RunAsync("minecraft", "instance", "show", "nope");
        show.Exit.Should().Be(1, show.Output + show.Error);
        show.Output.Should().Contain("rl minecraft play");

        (await rl.RunAsync(
            "minecraft", "instance", "create", "Solo", "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);
        var launch = await rl.RunAsync("minecraft", "instance", "launch", "solo");
        launch.Exit.Should().Be(1, launch.Output + launch.Error);
        launch.Output.Should().Contain("rl account login offline --name Player");
    }

    [Fact]
    public async Task ReadinessReportsEveryStepAndTurnsReadyOnlyForAnInstalledSelectedInstance()
    {
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var providers = new AccountProviderRegistry();
        providers.Register(new OfflineAccountProvider());
        var service = new AccountService(
            accounts, providers, () => new InMemorySecretVault());
        var offline = new OfflineAccountProvisioner(accounts, service, providers);
        var registry = new MinecraftInstanceRegistry(store);
        var readiness = new CliApp.MinecraftReadiness(accounts, registry);

        var fresh = await readiness.InspectAsync();

        fresh.Ready.Should().BeFalse();
        fresh.Steps.Select(step => step.Label).Should().Equal(
            "Account", "Instance", "Installed", "Ready to play");
        fresh.Steps.Should().OnlyContain(step => !step.Done && step.Command != null);
        fresh.Steps[0].Command.Should().Be("rl account login offline --name Player");
        fresh.Steps[1].Command.Should().Be("rl minecraft play");

        await offline.EnsureAsync("Ready_User", "minecraft");
        var instance = await registry.CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));
        await registry.SelectAsync(instance.Id);
        await store.SetAsync(
            new EntityRef(MinecraftInstance.ComponentId, instance.Id),
            instance with { Install = new MinecraftInstallState(ActiveSeal: "seal") });

        var ready = await readiness.InspectAsync();

        ready.Ready.Should().BeTrue();
        ready.Steps.Should().OnlyContain(step => step.Done && step.Command == null);
        ready.Summary.Should().Contain("Ready to play").And.Contain("Ready_User");

        var game = await readiness.InspectGameAsync();
        game.Id.Should().Be("eco:minecraft");
        game.Ready.Should().BeTrue();
        game.SelectedAccountId.Should().NotBeNull();
        game.SelectedInstanceId.Should().Be("main");
        game.Instances.Should().ContainSingle();
        game.Instances[0].Id.Should().Be("main");
        game.Instances[0].Selected.Should().BeTrue();
        game.Instances[0].Installed.Should().BeTrue();
    }
}
