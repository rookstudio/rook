using System.Globalization;
using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Tests.Client;
using Re.Daemon.Protocol;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

public sealed class ServerSmokeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Server_starts_over_a_real_socket_and_answers_status_and_queries()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();

        await using var client = fixture.CreateClient();
        var status = await client.GetStatusAsync().WaitAsync(Timeout);

        status.Listening.Should().BeTrue();
        status.Pid.Should().Be(Environment.ProcessId);
        status.PidAlive.Should().BeTrue();
        status.Snapshot.Should().NotBeNull("incompatible reason: {0}", status.IncompatibleReason);
        status.Snapshot!.WireVersion.Should().Be(DaemonWire.WireVersion);
        status.Snapshot.ApiMajor.Should().Be(ApplicationApiVersion.Major);
        status.Snapshot.ApiMinor.Should().Be(ApplicationApiVersion.Minor);
        status.Snapshot.ModuleContractVersion.Should().Be(
            ModuleContract.Version.ToString(CultureInfo.InvariantCulture));
        status.Snapshot.CatalogGeneration.Should().NotBeNullOrWhiteSpace();
        status.Snapshot.TrustMode.Should().Be("permissive");
        status.Snapshot.DaemonEpoch.Should().NotBeNullOrWhiteSpace();
        status.Snapshot.MaxInFlightCalls.Should().Be(DaemonLimits.MaxConcurrentCallsPerConnection);
        status.Snapshot.MaxStreamsPerConnection.Should().Be(DaemonLimits.MaxStreamsPerConnection);
        status.Snapshot.MaxEventHistory.Should().Be(DaemonLimits.MaxEventHistory);
        status.Snapshot.MaxRetainedOperations.Should().Be(DaemonLimits.MaxRetainedOperations);

        var overview = await client.GetOverviewAsync().WaitAsync(Timeout);
        overview.CatalogGeneration.Should().Be(status.Snapshot.CatalogGeneration);
        overview.Games.Should().ContainSingle(
            card => card.GameId == ServerFixtureGame.GameIdValue);

        var game = await client.GetGameAsync(ServerFixtureGame.GameIdValue).WaitAsync(Timeout);
        game.GameId.Should().Be(ServerFixtureGame.GameIdValue);

        var settings = await client.GetSettingsAsync().WaitAsync(Timeout);
        settings.CatalogGeneration.Should().Be(status.Snapshot.CatalogGeneration);
        settings.Settings.Should().NotBeEmpty();

        var unknown = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetTargetAsync(ServerFixtureGame.GameIdValue, "missing").WaitAsync(Timeout));
        unknown.Error.Code.Should().Be(ApiErrorCodes.TargetNotFound);

        status.Snapshot.ActiveOperations.Should().Be(0);
        status.Snapshot.Connections.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task Server_answers_ping_and_maps_an_unknown_discriminator_without_closing()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        raw.Hello.Should().NotBeNull();

        await raw.WriteFrameAsync(DaemonFrameKind.Ping, 0, new PingCall(123456789));
        var pongHeader = await raw.ReadHeaderAsync().WaitAsync(Timeout);
        pongHeader.Should().NotBeNull();
        pongHeader!.Value.Kind.Should().Be(DaemonFrameKind.Pong);
        pongHeader.Value.CorrelationId.Should().Be(0);
        var pong = await DaemonFrameCodec.ReadBodyAsync(
            raw.Stream, pongHeader.Value, DaemonProtocolJsonContext.Default.PongReply);
        pong.Nonce.Should().Be(123456789);

        var unknownBody = System.Text.Encoding.UTF8.GetBytes("{\"type\":\"no-such-call\"}");
        var unknownHeader = new DaemonFrameHeader(
            DaemonFrameKind.Call, 77, unknownBody.Length);
        var headerBytes = new byte[DaemonFrameHeader.Size];
        unknownHeader.Encode(headerBytes);
        await raw.WriteRawAsync([.. headerBytes, .. unknownBody]);

        var errorHeader = await raw.ReadHeaderAsync().WaitAsync(Timeout);
        errorHeader.Should().NotBeNull();
        errorHeader!.Value.Kind.Should().Be(DaemonFrameKind.Error);
        errorHeader.Value.CorrelationId.Should().Be(77);
        var error = await raw.ReadErrorAsync(errorHeader.Value);
        error.Code.Should().Be(DaemonErrorCodes.UnsupportedMethod);
        error.Details!["method"].Should().Be("no-such-call");

        // The connection stays open and serves the following typed call.
        var settingsReply = await raw.CallAsync(78, new GetSettingsCall()).WaitAsync(Timeout);
        settingsReply.Should().BeOfType<SettingsReply>();
    }
}
