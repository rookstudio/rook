using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.GameUpdates;
using Re.Cli.App;
using Re.Host;
using Re.Product;

namespace Re.Cli.Tests;

/// <summary>A command class that is declared but never added to a plugin is invisible: no help
/// line, no completion, no example check and no route. That happened to `game versions list` and
/// `game update policy` in wave 5, so the install-update surface now pins its registered route set
/// and runs both commands through the real host: adding a command without registering it fails
/// here first.</summary>
public sealed class GameUpdateRoutesTests
{
    private static readonly string[] ExpectedRoutes =
    [
        "re.platform/game.update.list",
        "re.platform/game.update.check",
        "re.platform/game.versions.list",
        "re.platform/game.update.policy",
        "re.platform/game.update.apply",
        "re.platform/game.verify",
        "re.platform/game.repair",
    ];

    [Fact]
    public async Task EveryDeclaredInstallUpdateCommandIsRegistered()
    {
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            GameUpdateProductPlugin.Id,
            new GameUpdateProductPlugin(new GameUpdateWorkflow(new GameStatusRegistry())),
            TrustLevel.Signed);
        await host.BuildAsync();

        var routes = host.Declarations(GameUpdateProductPlugin.Id)
            .Select(declaration => declaration.Id.Value)
            .ToArray();

        routes.Should().BeEquivalentTo(ExpectedRoutes);
    }

    [Fact]
    public async Task PolicyCommandReadsAndWritesThroughTheHost()
    {
        var settings = new MemoryPolicy();
        var harness = await HarnessAsync(settings);

        var read = await harness.RunAsync(["--json", "game", "update", "policy"]);
        read.Exit.Should().Be(0, read.Error);
        Status(read).Should().Be("Success");

        var write = await harness.RunAsync(
            ["--json", "game", "update", "policy", "--strict", "on"]);
        write.Exit.Should().Be(0, write.Error);
        settings.Values[GameUpdateSettingKeys.Strict].Should().Be("true");
    }

    [Fact]
    public async Task VersionsCommandAnswersARefusalInsteadOfAnUnknownRoute()
    {
        var harness = await HarnessAsync(new MemoryPolicy());

        var captured = await harness.RunAsync(
            ["--json", "game", "versions", "list", "--game", "eco:missing"]);

        captured.Exit.Should().NotBe(2, "an unregistered route parses as an unknown command");
        captured.Written.Should().Contain(GameUpdateErrorCodes.VersionsUnavailable);
    }

    private static async Task<SurfaceFixture.CliHarness> HarnessAsync(MemoryPolicy settings)
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (
                GameUpdateProductPlugin.Id,
                new GameUpdateProductPlugin(new GameUpdateWorkflow(
                    new GameStatusRegistry(), new GameUpdateSettings(settings))),
                TrustLevel.Signed));
        return harness;
    }

    private static string Status(SurfaceFixture.Captured captured)
    {
        using var document = JsonDocument.Parse(captured.Written);
        return document.RootElement.GetProperty("status").GetString()!;
    }

    private sealed class MemoryPolicy : IContentUpdatePolicySettings
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public Task<string> ReadAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(Values.TryGetValue(key, out var value) ? value : "false");

        public Task WriteAsync(string key, string value, CancellationToken ct = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
    }
}
