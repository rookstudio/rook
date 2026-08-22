using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Games;
using Re.Cli.Commands;
using Re.Cli;

namespace Re.Cli.Tests;

/// <summary>End-to-end CLI behavior: built-in and third-party commands run through the same
/// dispatch path, global flags switch render strategies, context rules hold, and unknown input
/// fails as a usage error on standard error.</summary>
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

        // Nothing on standard output: a shell pipeline downstream of this run must be able to tell
        // "no result" from "a result that happens to read like an error message".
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

    /// <summary>The envelope arrives alone. The prose lane is suppressed in machine mode, but the
    /// text renderer writes to Spectre's console and not through it, so nothing but an explicit
    /// branch keeps a table out of standard output — and a table there is not a cosmetic problem:
    /// it makes the whole stream unparseable for the consumer that asked for JSON.</summary>
    [Fact]
    public async Task Json_PluginList_DrawsNoTableAlongsideTheEnvelope()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());
        var captured = await harness.RunAsync(["--json", "plugin", "list"]);

        captured.Exit.Should().Be(0);
        using var doc = ParseWholeOutput(captured);
        Data(doc).GetProperty("plugins").GetArrayLength().Should().Be(1);

        // A column header of the fallback table. The envelope spells its members in camelCase, so
        // this exact string reaches standard output only if the renderer ran.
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
    public async Task CorruptContextFile_DegradesToNoContext()
    {
        var dir = SurfaceFixture.ConfigDir();
        var harness = await SurfaceFixture.BuildCliAsync(dir);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "context.json"), "not-json{{");

        var captured = await harness.RunAsync(["--json", "game"]);

        captured.Exit.Should().Be(0);
        using var doc = ParseWholeOutput(captured);
        Data(doc).GetProperty("game").ValueKind.Should().Be(JsonValueKind.Null);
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

        // On standard output, in the envelope: a machine consumer that asked for JSON gets the
        // failure in the same shape as a success, rather than having to read standard error to
        // learn what happened.
        using var doc = ParseWholeOutput(captured);
        var root = doc.RootElement;
        root.GetProperty("status").GetString().Should().Be("Failure");
        root.GetProperty("exitCode").GetInt32().Should().Be(1);
        root.GetProperty("data").ValueKind.Should().Be(JsonValueKind.Null);

        var diagnostic = Diagnostics(root)[0];
        diagnostic.GetProperty("code").GetString().Should().Be("RCL3002");
        diagnostic.GetProperty("message").GetString().Should().Contain("boom 'x'");

        // Nothing on standard error: a diagnostic the handler never wrote itself reaches the
        // envelope and stops there. In prose mode the same failure is written to standard error
        // instead — asserted where the sample plugin fails.
        captured.Error.Should().BeEmpty();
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

    /// <summary>The state every launcher is in before a game plugin is installed: nothing declares
    /// the games extension point at all. The refusal has to read the same as for an unknown game —
    /// the alternative, and what happened until the point was queried in the form that permits "no",
    /// was the name of a .NET exception type on the first run anyone ever makes.</summary>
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

    /// <summary>Parses standard output as the envelope — the whole of it, and nothing but it.</summary>
    /// <remarks>Reading only a prefix would let a Spectre table printed after the envelope pass
    /// unnoticed, and the consumer this contract exists for parses the stream, not a prefix of it.
    /// The document is returned rather than its root because the root borrows the document's
    /// buffer, so the caller has to keep it alive.</remarks>
    private static JsonDocument ParseWholeOutput(SurfaceFixture.Captured captured)
    {
        var text = captured.Written.Trim();
        text.Should().StartWith("{").And.EndWith("}", "the envelope is all that standard output carries");
        return JsonDocument.Parse(text);
    }

    /// <summary>The envelope's payload, asserted to be present first: a missing <c>data</c> and a
    /// <c>data</c> of <see langword="null"/> both throw from <c>GetProperty</c> otherwise, and only
    /// one of them is a handler that produced nothing.</summary>
    private static JsonElement Data(JsonDocument envelope)
    {
        var data = envelope.RootElement.GetProperty("data");
        data.ValueKind.Should().Be(JsonValueKind.Object, "the handler's result is the payload");
        return data;
    }

    /// <summary>The envelope's diagnostics, asserted non-empty: an empty array indexed at zero
    /// throws an exception that says nothing about which contract broke.</summary>
    private static List<JsonElement> Diagnostics(JsonElement envelope)
    {
        var diagnostics = envelope.GetProperty("diagnostics").EnumerateArray().ToList();
        diagnostics.Should().NotBeEmpty("a failure explains itself through diagnostics");
        return diagnostics;
    }
}
