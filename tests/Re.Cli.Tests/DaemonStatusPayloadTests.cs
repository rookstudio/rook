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

        captured.Exit.Should().Be(1, "no daemon is listening");
        using var document = JsonDocument.Parse(captured.Written.Trim());
        var payload = document.RootElement.GetProperty("data").GetProperty("payload");
        payload.GetProperty("listening").GetBoolean().Should().BeFalse();
        payload.GetProperty("socketPath").GetString().Should().NotBeNullOrWhiteSpace();
        payload.TryGetProperty("pidAlive", out var alive).Should().BeTrue();
        alive.GetBoolean().Should().BeFalse();
    }

    private sealed class NoopLauncher : IDaemonLauncher
    {
        public Task<int?> StartAsync(CancellationToken ct) => Task.FromResult<int?>(null);
    }
}
