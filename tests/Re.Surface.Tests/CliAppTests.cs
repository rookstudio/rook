using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Games;
using Re.Surface.Commands;
using Re.Surface.Spectre;

namespace Re.Surface.Tests;

/// <summary>End-to-end CLI behavior: built-in and third-party commands run through the same
/// dispatch path, global flags switch render strategies, context rules hold, and unknown input
/// fails with a rendered error.</summary>
public class CliAppTests
{
    [Fact]
    public async Task Game_ShowsContext_ExitZero()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());
        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["game"]));

        captured.Exit.Should().Be(0);
        captured.Written.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Json_Game_EmitsNullWhenNoContext()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());
        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["--json", "game"]));

        captured.Exit.Should().Be(0);
        using var doc = JsonDocument.Parse(captured.Written);
        doc.RootElement.GetProperty("game").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task PluginList_ListsInstalledPlugins()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["plugin", "list"]));

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("test.plugin");
    }

    [Fact]
    public async Task UnknownCommand_ExitOne_ErrorRendered()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());
        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["nope"]));

        captured.Exit.Should().Be(1);
        captured.Written.Should().Contain("unknown command");
    }

    [Fact]
    public async Task Json_PluginList_WithTwoPlugins_ThreeRows()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted),
            (new PluginId("game.minecraft"), new SurfaceFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Signed));
        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["--json", "plugin", "list"]));

        captured.Exit.Should().Be(0);
        using var doc = JsonDocument.Parse(captured.Written);
        var ids = doc.RootElement.GetProperty("plugins").EnumerateArray()
            .Select(p => p.GetProperty("id").GetProperty("value").GetString())
            .ToList();
        ids.Should().HaveCount(3); // two fixtures + the built-in re.surface plugin.
        ids.Should().Contain("test.plugin").And.Contain("game.minecraft").And.Contain("re.surface");
    }

    [Fact]
    public async Task GameFlag_OverridesPersistent()
    {
        var dir = SurfaceFixture.ConfigDir();
        var harness = await SurfaceFixture.BuildCliAsync(
            dir,
            (new PluginId("game.minecraft"), new SurfaceFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Trusted));
        harness.Context.Select(new GameId("minecraft"));

        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["--json", "game", "--game", "terraria"]));

        captured.Exit.Should().Be(0);
        using var doc = JsonDocument.Parse(captured.Written);
        doc.RootElement.GetProperty("game").GetString().Should().Be("terraria");
    }

    [Fact]
    public async Task CorruptContextFile_DegradesToNoContext()
    {
        var dir = SurfaceFixture.ConfigDir();
        var harness = await SurfaceFixture.BuildCliAsync(dir);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "context.json"), "not-json{{");

        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["--json", "game"]));

        captured.Exit.Should().Be(0);
        using var doc = JsonDocument.Parse(captured.Written);
        doc.RootElement.GetProperty("game").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Select_WritesPersistent_AgainstDefinitions()
    {
        var dir = SurfaceFixture.ConfigDir();
        var harness = await SurfaceFixture.BuildCliAsync(
            dir,
            (new PluginId("game.minecraft"), new SurfaceFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Trusted));

        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["game", "select", "minecraft"]));

        captured.Exit.Should().Be(0);
        harness.Context.Current.Should().Be(new GameId("minecraft"));
    }

    [Fact]
    public async Task Json_CommandFailure_CarriesRealMessage()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["--json", "boom", "x"]));

        captured.Exit.Should().Be(1);
        using var doc = JsonDocument.Parse(captured.Error);
        doc.RootElement.GetProperty("error").GetProperty("message").GetString().Should().Contain("boom 'x'");
    }

    [Fact]
    public async Task Select_UnknownGame_Refused_NoPersist()
    {
        var dir = SurfaceFixture.ConfigDir();
        var harness = await SurfaceFixture.BuildCliAsync(
            dir,
            (new PluginId("game.minecraft"), new SurfaceFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Trusted));

        var captured = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["game", "select", "terraria"]));

        captured.Exit.Should().NotBe(0);
        harness.Context.Current.Should().BeNull();
    }

    [Fact]
    public async Task BuiltinAndPluginCommands_RunThroughSamePath()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));

        var echo = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["echo", "hi"]));
        echo.Exit.Should().Be(0);
        echo.Written.Should().Contain("hi");

        var game = await SurfaceFixture.CaptureAsync(() => harness.App.RunAsync(["game"]));
        game.Exit.Should().Be(0);

        harness.Host.Declarations(ReSurfacePlugin.PluginId)
            .Select(d => d.Id.Value).Should().Contain("re.cli/game.show");
        harness.Host.Declarations(SurfaceFixture.TestPlugin.Id)
            .Select(d => d.Id.Value).Should().Contain("test.echo");
    }
}