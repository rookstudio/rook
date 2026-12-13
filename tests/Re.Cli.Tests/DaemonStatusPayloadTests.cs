using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Operations;
using Re.Cli.App;

namespace Re.Cli.Tests;

/// <summary>The daemon status surface must carry a typed payload even when no daemon is running;
/// the GUI reads that shape instead of parsing labels.</summary>
public sealed class DaemonStatusPayloadTests
{
    [Fact]
    public async Task DaemonStatusCarriesItsTypedPayloadWhenNotRunning()
    {
        var gateway = new DaemonGateway(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "daemon.sock"),
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "daemon.pid"),
            new NoopLauncher());
        var plugin = new DaemonProductPlugin(gateway, machineReadable: true);
        var rl = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (DaemonProductPlugin.Id, plugin, TrustLevel.Trusted));

        var captured = await rl.RunAsync("--json", "daemon", "status");

        captured.Exit.Should().Be(0, "asking whether the daemon runs is a successful read either way");
        using var document = JsonDocument.Parse(captured.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        data.GetProperty("fields").EnumerateArray().Should().Contain(field =>
            field.GetProperty("label").GetString() == "Running"
            && field.GetProperty("value").GetString() == "false");
        var payload = data.GetProperty("payload");
        payload.GetProperty("listening").GetBoolean().Should().BeFalse();
        payload.GetProperty("running").GetBoolean().Should().BeFalse();
        payload.GetProperty("socketPath").GetString().Should().NotBeNullOrWhiteSpace();
        payload.TryGetProperty("pidAlive", out var alive).Should().BeTrue();
        alive.GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task StoppedDaemonOffersTheStartCommand()
    {
        var result = await (await BuildAsync()).RunAsync("daemon", "status");
        result.Exit.Should().Be(0);
        result.Written.Should().Contain("not running").And.Contain("rl daemon start").And.NotContain("rl ops list");
    }

    [Fact]
    public async Task OpsListWithoutADaemonIsAnEmptySuccessfulRead()
    {
        var rl = await BuildAsync();

        var human = await rl.RunAsync("ops", "list");
        human.Written.Should().Contain("daemon is stopped").And.Contain("rl daemon start");
        var captured = await rl.RunAsync("--json", "ops", "list");

        captured.Exit.Should().Be(0, "an absent daemon hosts no operations, which is an empty list");
        using var document = JsonDocument.Parse(captured.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("fields").EnumerateArray().Should().Contain(field =>
            field.GetProperty("label").GetString() == "Running"
            && field.GetProperty("value").GetString() == "false");
        data.GetProperty("payload").GetProperty("operations").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task StoppingAnAbsentDaemonSucceeds()
    {
        var rl = await BuildAsync();

        var captured = await rl.RunAsync("daemon", "stop");

        captured.Exit.Should().Be(0, "the requested state — stopped — is already in place");
        captured.Written.Should().Contain("not running");
    }

    private static Task<SurfaceFixture.CliHarness> BuildAsync()
    {
        var gateway = new DaemonGateway(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "daemon.sock"),
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "daemon.pid"),
            new NoopLauncher());
        var plugin = new DaemonProductPlugin(gateway, machineReadable: true);
        return SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (DaemonProductPlugin.Id, plugin, TrustLevel.Trusted));
    }

    private sealed class NoopLauncher : IDaemonLauncher
    {
        public Task<int?> StartAsync(CancellationToken ct) => Task.FromResult<int?>(null);
    }
}
