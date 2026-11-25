using System.Text.Json;
using FluentAssertions;
using Re.Product;

namespace Re.Acceptance.Tests.Product;

/// <summary>The machine surface a GUI reads: <c>--json</c> results carry a versioned typed payload
/// alongside the flat fields, so a surface never has to parse labels. These tests go through the
/// shipping product commands and the real acceptance harness.</summary>
public sealed class TypedPayloadTests
{
    [Fact]
    public async Task AccountLoginAndListCarryTheAccountPickerPayload()
    {
        await using var rl = await Launcher.StartAsync();

        var login = await rl.RunAsync(
            "--json", "account", "login", "offline", "--name", "Gui_User");
        login.Exit.Should().Be(0, login.Output + login.Error);
        using (var document = JsonDocument.Parse(login.Output.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("schemaVersion").GetInt32().Should().Be(LauncherContract.Version);
            var account = data.GetProperty("payload");
            account.GetProperty("id").GetString().Should().Be("offline:gui_user");
            account.GetProperty("username").GetString().Should().Be("Gui_User");
            account.GetProperty("provider").GetString().Should().Be("offline");
            account.GetProperty("offline").GetBoolean().Should().BeTrue();
            account.GetProperty("selected").GetBoolean().Should().BeTrue();
        }

        var list = await rl.RunAsync("--json", "account", "list");
        list.Exit.Should().Be(0, list.Output + list.Error);
        using var listed = JsonDocument.Parse(list.Output.Trim());
        var payload = listed.RootElement.GetProperty("data").GetProperty("payload");
        payload.GetProperty("selectedAccountId").GetString().Should().Be("offline:gui_user");
        payload.GetProperty("accounts").GetArrayLength().Should().Be(1);
        payload.GetProperty("accounts")[0].GetProperty("id").GetString()
            .Should().Be("offline:gui_user");
    }

    [Fact]
    public async Task InstanceListAndShowCarryTheDurableInstanceShape()
    {
        await using var rl = await Launcher.StartAsync();
        var created = await rl.RunAsync(
            "minecraft", "instance", "create", "Gui Instance",
            "--game-version", Vanilla.Version,
            "--loader", "fabric", "--loader-version", "0.15.11");
        created.Exit.Should().Be(0, created.Output + created.Error);

        var list = await rl.RunAsync("--json", "minecraft", "instance", "list");
        list.Exit.Should().Be(0, list.Output + list.Error);
        using (var document = JsonDocument.Parse(list.Output.Trim()))
        {
            var payload = document.RootElement.GetProperty("data").GetProperty("payload");
            payload.GetProperty("selectedInstanceId").GetString().Should().Be("gui-instance");
            var instance = payload.GetProperty("instances")[0];
            instance.GetProperty("id").GetString().Should().Be("gui-instance");
            instance.GetProperty("name").GetString().Should().Be("Gui Instance");
            instance.GetProperty("gameId").GetString().Should().Be("eco:minecraft");
            instance.GetProperty("gameVersion").GetString().Should().Be(Vanilla.Version);
            instance.GetProperty("selected").GetBoolean().Should().BeTrue();
            instance.GetProperty("installed").GetBoolean().Should().BeFalse();
            instance.GetProperty("loader").GetProperty("name").GetString().Should().Be("Fabric");
            instance.GetProperty("loader").GetProperty("version").GetString().Should().Be("0.15.11");
            instance.GetProperty("launch").GetProperty("maximumMemoryMiB").GetInt32()
                .Should().Be(4096);
        }

        var show = await rl.RunAsync(
            "--json", "minecraft", "instance", "show", "gui-instance");
        show.Exit.Should().Be(0, show.Output + show.Error);
        using var shown = JsonDocument.Parse(show.Output.Trim());
        shown.RootElement.GetProperty("data").GetProperty("payload")
            .GetProperty("id").GetString().Should().Be("gui-instance");
    }

    [Fact]
    public async Task PlanAndInstallCarryTheConsentAndOutcomePayload()
    {
        await using var rl = await Launcher.StartAsync();
        var created = await rl.RunAsync(
            "minecraft", "instance", "create", "Gui Install",
            "--game-version", Vanilla.Version);
        created.Exit.Should().Be(0, created.Output + created.Error);

        var plan = await rl.RunAsync(
            "--json", "minecraft", "instance", "plan", "gui-install");
        plan.Exit.Should().Be(0, plan.Output + plan.Error);
        using (var document = JsonDocument.Parse(plan.Output.Trim()))
        {
            var payload = document.RootElement.GetProperty("data").GetProperty("payload");
            payload.GetProperty("instanceId").GetString().Should().Be("gui-install");
            payload.GetProperty("stageCount").GetInt32().Should().BePositive();
            payload.GetProperty("sources").EnumerateArray()
                .Select(source => source.GetProperty("prefix").GetString())
                .Should().Contain("https://piston-meta.mojang.com/");
        }

        var install = await rl.RunAsync(
            "--json", "minecraft", "instance", "install", "gui-install",
            "--allow-sources", "all");
        install.Exit.Should().Be(0, install.Output + install.Error);
        using var installed = JsonDocument.Parse(install.Output.Trim());
        var result = installed.RootElement.GetProperty("data").GetProperty("payload");
        result.GetProperty("instanceId").GetString().Should().Be("gui-install");
        result.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        result.GetProperty("outcome").GetString().Should().Be("Complete");
        result.GetProperty("applied").GetInt32().Should().BePositive();
    }

    [Fact]
    public async Task PlayCarriesWhichStageWasReachedAndTheLaunchOutcome()
    {
        await using var rl = await Launcher.StartAsync();

        var play = await rl.RunAsync(
            "--json", "minecraft", "play", "--game-version", Vanilla.Version,
            "--offline-name", "Gui_User", "--yes");

        play.Exit.Should().Be(0, play.Output + play.Error);
        using var document = JsonDocument.Parse(play.Output.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("schemaVersion").GetInt32().Should().Be(LauncherContract.Version);
        var payload = data.GetProperty("payload");
        payload.GetProperty("username").GetString().Should().Be("Gui_User");
        payload.GetProperty("instanceId").GetString().Should().Be("main");
        payload.GetProperty("minecraftVersion").GetString().Should().Be(Vanilla.Version);
        payload.GetProperty("install").GetString().Should().Be("installed");
        payload.GetProperty("launch").GetString().Should().Be("started");
        payload.GetProperty("launchResult").GetProperty("started").GetBoolean().Should().BeTrue();
        payload.GetProperty("launchResult").GetProperty("approved").GetBoolean().Should().BeTrue();
        rl.Java.Ran.Should().BeTrue();
    }

    [Fact]
    public async Task PlayWithoutLaunchConsentCarriesTheExactNextCommand()
    {
        await using var rl = await Launcher.StartAsync();

        var play = await rl.RunAsync(
            "--json", "minecraft", "play", "--game-version", Vanilla.Version,
            "--offline-name", "Gui_User", "--allow-sources", "all");

        play.Exit.Should().Be(1, play.Output + play.Error);
        using var document = JsonDocument.Parse(play.Output.Trim());
        var payload = document.RootElement.GetProperty("data").GetProperty("payload");
        payload.GetProperty("install").GetString().Should().Be("installed");
        payload.GetProperty("launch").GetString().Should().Be("not-started");
        payload.GetProperty("next").GetString()
            .Should().Be("rl minecraft play main --allow-launch");
    }
}
