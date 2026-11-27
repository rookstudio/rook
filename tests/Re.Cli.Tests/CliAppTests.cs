using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Games;
using Re.Cli.Commands;
using Re.Cli;

namespace Re.Cli.Tests;

/// <summary>End-to-end CLI: built-in and plugin commands share one dispatch, global flags switch rendering, unknown input is a stderr usage error.</summary>
public class CliAppTests
{
    [Fact]
    public async Task Game_ShowsContext_ExitZero()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());
        var captured = await harness.RunAsync(["game"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Json_Game_EmitsNullWhenNoContext()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());
        var captured = await harness.RunAsync(["--json", "game"]);

        captured.Exit.Should().Be(0);
        using var doc = ParseWholeOutput(captured);
        Data(doc).GetProperty("game").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task PluginList_ListsInstalledPlugins()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        var captured = await harness.RunAsync(["plugin", "list"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("test.plugin");
    }

    [Fact]
    public async Task UnknownCommand_IsAUsageError_OnStandardError()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());
        var captured = await harness.RunAsync(["nope"]);

        captured.Exit.Should().Be(2);
        captured.Error.Should().Contain("RCL1001").And.Contain("Unknown command 'nope'");

        // Nothing on stdout: a downstream pipeline must tell "no result" from "an error message".
        captured.Written.Should().BeEmpty();
    }

    [Fact]
    public async Task Json_UnknownCommand_CarriesTheUsageErrorInTheEnvelope()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());
        var captured = await harness.RunAsync(["--json", "nope"]);

        captured.Exit.Should().Be(2);
        using var doc = ParseWholeOutput(captured);
        var root = doc.RootElement;
        root.GetProperty("status").GetString().Should().Be("UsageError");
        root.GetProperty("exitCode").GetInt32().Should().Be(2);
        root.GetProperty("data").ValueKind.Should().Be(JsonValueKind.Null);
        Diagnostics(root)[0].GetProperty("code").GetString().Should().Be("RCL1001");
    }

    [Fact]
    public async Task Json_PluginList_WithTwoPlugins_ThreeRows()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted),
            (new PluginId("game.minecraft"), new SurfaceFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Signed));
        var captured = await harness.RunAsync(["--json", "plugin", "list"]);

        captured.Exit.Should().Be(0);
        using var doc = ParseWholeOutput(captured);
        var ids = Data(doc).GetProperty("plugins").EnumerateArray()
            .Select(p => p.GetProperty("id").GetProperty("value").GetString())
            .ToList();
        ids.Should().HaveCount(3); // two fixtures + the built-in re.cli plugin.
        ids.Should().Contain("test.plugin").And.Contain("game.minecraft").And.Contain("re.cli");
    }

    /// <summary>Machine mode must emit the envelope alone; any table beside it makes stdout unparseable.</summary>
    [Fact]
    public async Task Json_PluginList_DrawsNoTableAlongsideTheEnvelope()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());
        var captured = await harness.RunAsync(["--json", "plugin", "list"]);

        captured.Exit.Should().Be(0);
        using var doc = ParseWholeOutput(captured);
        Data(doc).GetProperty("plugins").GetArrayLength().Should().Be(1);

        // camelCase-only envelope means "State" appears only if the fallback table ran.
        captured.Written.Should().NotContain("State");
    }

    [Fact]
    public async Task GameFlag_OverridesPersistent()
    {
        var dir = SurfaceFixture.ConfigDir();
        var harness = await SurfaceFixture.BuildCliAsync(
            dir,
            (new PluginId("game.minecraft"), new SurfaceFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Trusted));
        harness.Context.Select(new GameId("minecraft"));

        var captured = await harness.RunAsync(["--json", "game", "--game", "terraria"]);

        captured.Exit.Should().Be(0);
        using var doc = ParseWholeOutput(captured);
        Data(doc).GetProperty("game").GetString().Should().Be("terraria");
    }

    [Fact]
    public async Task CorruptContextFile_ReportsActionableFailureAndPreservesEvidence()
    {
        var dir = SurfaceFixture.ConfigDir();
        var harness = await SurfaceFixture.BuildCliAsync(dir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "context.json");
        const string corrupt = "not-json{{";
        File.WriteAllText(path, corrupt);

        var captured = await harness.RunAsync(["--json", "game"]);

        captured.Exit.Should().Be(1);
        captured.Written.Should().Contain("corrupt");
        File.ReadAllText(path).Should().Be(corrupt);
    }

    [Fact]
    public async Task Select_WritesPersistent_AgainstDefinitions()
    {
        var dir = SurfaceFixture.ConfigDir();
        var harness = await SurfaceFixture.BuildCliAsync(
            dir,
            (new PluginId("game.minecraft"), new SurfaceFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Trusted));

        var captured = await harness.RunAsync(["game", "select", "minecraft"]);

        captured.Exit.Should().Be(0);
        harness.Context.Current.Should().Be(new GameId("minecraft"));
    }

    [Fact]
    public async Task Json_CommandFailure_CarriesRealMessage()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        var captured = await harness.RunAsync(["--json", "boom", "x"]);

        captured.Exit.Should().Be(1);

        // In JSON mode the failure travels in the envelope, same shape as a success.
        using var doc = ParseWholeOutput(captured);
        var root = doc.RootElement;
        root.GetProperty("status").GetString().Should().Be("Failure");
        root.GetProperty("exitCode").GetInt32().Should().Be(1);
        root.GetProperty("data").ValueKind.Should().Be(JsonValueKind.Null);

        var diagnostic = Diagnostics(root)[0];
        diagnostic.GetProperty("code").GetString().Should().Be("RCL3002");
        diagnostic.GetProperty("message").GetString().Should().Contain("boom 'x'");

        // The diagnostic stops at the envelope; in prose mode it goes to stderr (asserted in
        // SampleModsPluginTests).
        captured.Error.Should().BeEmpty();
    }

    [Fact]
    public async Task Json_ResultFailure_AlsoWritesAnActionableStderrLine()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        var captured = await harness.RunAsync(["--json", "fail", "the package was revoked"]);

        captured.Exit.Should().Be(1);
        using var doc = ParseWholeOutput(captured);
        doc.RootElement.GetProperty("status").GetString().Should().Be("Failure");
        captured.Error.Should().Contain("rl: error:")
            .And.Contain("the package was revoked");
    }

    [Fact]
    public async Task Select_UnknownGame_Refused_NoPersist()
    {
        var dir = SurfaceFixture.ConfigDir();
        var harness = await SurfaceFixture.BuildCliAsync(
            dir,
            (new PluginId("game.minecraft"), new SurfaceFixture.GamePlugin(new GameId("minecraft"), "Minecraft"), TrustLevel.Trusted));

        var captured = await harness.RunAsync(["game", "select", "terraria"]);

        captured.Exit.Should().NotBe(0);
        harness.Context.Current.Should().BeNull();
    }

    /// <summary>With no game plugin installed, select must refuse like an unknown game — not with an exception type name.</summary>
    [Fact]
    public async Task Select_WithNoGamePluginInstalled_RefusesInThePluginsWords()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());

        var captured = await harness.RunAsync(["game", "select", "minecraft"]);

        captured.Exit.Should().Be(1);
        captured.Error.Should().Contain("is not registered").And.NotContain("KeyNotFound");
        harness.Context.Current.Should().BeNull();
    }

    [Fact]
    public async Task BuiltinAndPluginCommands_RunThroughSamePath()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));

        var echo = await harness.RunAsync(["echo", "hi"]);
        echo.Exit.Should().Be(0);
        echo.Written.Should().Contain("hi");

        var game = await harness.RunAsync(["game"]);
        game.Exit.Should().Be(0);

        harness.Host.Declarations(ReCliPlugin.PluginId)
            .Select(d => d.Id.Value).Should().Contain("re.cli/game");
        harness.Host.Declarations(SurfaceFixture.TestPlugin.Id)
            .Select(d => d.Id.Value).Should().Contain("test.echo");
    }

    /// <summary>Parses stdout as the whole envelope, so a trailing table fails the parse.</summary>
    /// <remarks>Returns the document because the root borrows its buffer.</remarks>
    private static JsonDocument ParseWholeOutput(SurfaceFixture.Captured captured)
    {
        var text = captured.Written.Trim();
        text.Should().StartWith("{").And.EndWith("}", "the envelope is all that standard output carries");
        return JsonDocument.Parse(text);
    }

    /// <summary>The envelope's payload, present and an object; absent and null must not fail identically.</summary>
    private static JsonElement Data(JsonDocument envelope)
    {
        var data = envelope.RootElement.GetProperty("data");
        data.ValueKind.Should().Be(JsonValueKind.Object, "the handler's result is the payload");
        return data;
    }

    /// <summary>The envelope's diagnostics, asserted non-empty before indexing.</summary>
    private static List<JsonElement> Diagnostics(JsonElement envelope)
    {
        var diagnostics = envelope.GetProperty("diagnostics").EnumerateArray().ToList();
        diagnostics.Should().NotBeEmpty("a failure explains itself through diagnostics");
        return diagnostics;
    }
}
