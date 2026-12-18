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
    public async Task PluginList_Diagnostics_ShowsRefusedPointVerdicts()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (SignedPointOwner.Id, new SignedPointOwner(), TrustLevel.Trusted),
            (SignedPointContributor.Id, new SignedPointContributor(), TrustLevel.Unsigned));
        var captured = await harness.RunAsync(["plugin", "list", "--diagnostics"]);

        captured.Exit.Should().Be(0);
        captured.Written.Should().Contain("test/signed-point").And.Contain("DeniedByTrust")
            .And.Contain("below the point's minimum");

        var json = await harness.RunAsync(["--json", "plugin", "list", "--diagnostics"]);

        json.Exit.Should().Be(0);
        using var doc = ParseWholeOutput(json);
        var diagnostic = Data(doc).GetProperty("diagnostics").EnumerateArray()
            .Should().ContainSingle().Which;
        diagnostic.GetProperty("point").GetProperty("value").GetString()
            .Should().Be(SignedPointOwner.Point.Value);
        diagnostic.GetProperty("source").GetProperty("value").GetString()
            .Should().Be(SignedPointContributor.Id.Value);
        diagnostic.GetProperty("verdict").GetString().Should().Be("DeniedByTrust");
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

    /// <summary>One mistyped command is one mistake: the router and the root parser must not each
    /// report it.</summary>
    [Fact]
    public async Task UnknownCommand_IsReportedOnce()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());
        var captured = await harness.RunAsync(["bogus"]);

        captured.Exit.Should().Be(2);
        captured.Error.Split('\n')
            .Count(line => line.Contains("bogus", StringComparison.Ordinal))
            .Should().Be(1);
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
        doc.RootElement.GetProperty("nextCommands").EnumerateArray().Should().BeEmpty(
            "prose Next advice is never tokenized into argv");
        var diagnostic = Diagnostics(doc.RootElement)[0];
        diagnostic.GetProperty("code").GetString().Should().Be("test.failed");
        diagnostic.GetProperty("message").GetString().Should().Be("the package was revoked");
        captured.Error.Should().Contain("rl: error:")
            .And.Contain("the package was revoked");

        var malformed = await harness.RunAsync(["--json", "fail", "malformed next"]);
        malformed.Exit.Should().Be(1);
        using var malformedDoc = ParseWholeOutput(malformed);
        malformedDoc.RootElement.GetProperty("status").GetString().Should().Be("Failure");
        malformedDoc.RootElement.GetProperty("nextCommands").GetArrayLength().Should().Be(0);
        malformed.Error.Should().Contain("rl: error:").And.Contain("malformed next");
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

        harness.Host.Declarations(ReCliPlugin.PluginId)
            .Select(d => d.Id.Value).Should().Contain("re.cli/plugin.list");
        harness.Host.Declarations(SurfaceFixture.TestPlugin.Id)
            .Select(d => d.Id.Value).Should().Contain("test.echo");
    }

    private interface ISignedPointValue { }

    private sealed class SignedPointOwner : IPlugin
    {
        public static readonly PluginId Id = new("test.signed-point-owner");
        public static readonly ExtensionPointId Point = new("test/signed-point");

        public void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint<ISignedPointValue>(
                Point,
                new ExtensionPointPolicy(MinimumTrust: TrustLevel.Signed));

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class SignedPointContributor : IPlugin
    {
        public static readonly PluginId Id = new("test.signed-point-contributor");

        public void Configure(IPluginBuilder builder) =>
            builder.Contribute<ISignedPointValue>(SignedPointOwner.Point, new SignedPointValue());

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class SignedPointValue : ISignedPointValue { }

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
