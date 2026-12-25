using System.Globalization;
using FluentAssertions;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Tests.Protocol;

public sealed class HandshakeAndCodesTests
{
    [Fact]
    public void Wire_constants_and_frame_kind_values_are_stable()
    {
        DaemonWire.Magic.Should().Be("RKD1");
        DaemonWire.WireVersion.Should().Be(1);
        DaemonFrameHeader.Size.Should().Be(16);

        ((byte)DaemonFrameKind.Hello).Should().Be(1);
        ((byte)DaemonFrameKind.Call).Should().Be(2);
        ((byte)DaemonFrameKind.Reply).Should().Be(3);
        ((byte)DaemonFrameKind.Event).Should().Be(4);
        ((byte)DaemonFrameKind.StreamControl).Should().Be(5);
        ((byte)DaemonFrameKind.Error).Should().Be(6);
        ((byte)DaemonFrameKind.Ping).Should().Be(7);
        ((byte)DaemonFrameKind.Pong).Should().Be(8);
        Enum.GetValues<DaemonFrameKind>().Should().HaveCount(8);
        DaemonWire.IsKnownFrameKind((byte)0).Should().BeFalse();
        DaemonWire.IsKnownFrameKind((byte)9).Should().BeFalse();
        DaemonWire.IsKnownFrameKind((byte)1).Should().BeTrue();
        DaemonWire.IsKnownFrameKind((byte)8).Should().BeTrue();
    }

    [Fact]
    public void Capabilities_have_the_documented_bit_values_and_subset_rules()
    {
        ((uint)DaemonCapabilities.None).Should().Be(0);
        ((uint)DaemonCapabilities.Queries).Should().Be(1);
        ((uint)DaemonCapabilities.Plans).Should().Be(2);
        ((uint)DaemonCapabilities.Operations).Should().Be(4);
        ((uint)DaemonCapabilities.Prompts).Should().Be(8);
        ((uint)DaemonCapabilities.Cancel).Should().Be(16);
        ((uint)DaemonCapabilities.StateWatch).Should().Be(32);
        ((uint)DaemonCapabilities.OperationWatch).Should().Be(64);
        ((uint)DaemonCapabilities.DaemonControl).Should().Be(128);
        ((uint)DaemonCapabilities.Reload).Should().Be(256);
        ((uint)DaemonCapabilities.Drain).Should().Be(512);
        ((uint)DaemonCapabilities.ScheduledOperations).Should().Be(1024);
        ((uint)DaemonCapabilities.ModuleOperations).Should().Be(2048);
        ((uint)DaemonCapabilities.Diagnostics).Should().Be(4096);
        ((uint)DaemonCapabilities.Surfaces).Should().Be(8192);
        ((uint)DaemonCapabilities.SurfaceInstall).Should().Be(16384);
        ((uint)DaemonCapabilities.SurfaceRemove).Should().Be(32768);
        ((uint)DaemonCapabilities.SurfaceForm).Should().Be(65536);
        ((uint)DaemonCapabilities.SurfaceExchange).Should().Be(131072);
        DaemonHandshake.SurfaceFormApiMinor.Should().Be(9);
        DaemonHandshake.SurfaceExchangeApiMinor.Should().Be(10);

        var server = DaemonCapabilities.Queries | DaemonCapabilities.Operations;
        DaemonHandshake.SatisfiesCapabilities(server, DaemonCapabilities.Queries)
            .Should().BeTrue();
        DaemonHandshake.SatisfiesCapabilities(
                server, DaemonCapabilities.Queries | DaemonCapabilities.Operations)
            .Should().BeTrue();
        DaemonHandshake.SatisfiesCapabilities(
                server, DaemonCapabilities.Queries | DaemonCapabilities.Reload)
            .Should().BeFalse();
        DaemonHandshake.UnsupportedCapabilities(
                server, DaemonCapabilities.Queries | DaemonCapabilities.Reload)
            .Should().Be(DaemonCapabilities.Reload);
        DaemonHandshake.UnsupportedCapabilities(
                server, (DaemonCapabilities)(1u << 31))
            .Should().Be((DaemonCapabilities)(1u << 31));

        var response = ProtocolTestData.HelloResponse();
        var preview = response with
        {
            Capabilities = response.Capabilities | DaemonCapabilities.SurfaceInstall,
            NegotiatedApiMinor = DaemonHandshake.SurfaceInstallApiMinor,
        };
        DaemonHandshake.OffersFeature(
                preview,
                DaemonCapabilities.SurfaceInstall,
                DaemonHandshake.SurfaceInstallApiMinor)
            .Should().BeTrue();
        DaemonHandshake.OffersFeature(
                preview with { NegotiatedApiMinor = DaemonHandshake.SurfaceInstallApiMinor - 1 },
                DaemonCapabilities.SurfaceInstall,
                DaemonHandshake.SurfaceInstallApiMinor)
            .Should().BeFalse();
        DaemonHandshake.OffersFeature(
                response,
                DaemonCapabilities.SurfaceInstall,
                DaemonHandshake.SurfaceInstallApiMinor)
            .Should().BeFalse();

        var removal = response with
        {
            Capabilities = response.Capabilities
                | DaemonCapabilities.SurfaceInstall
                | DaemonCapabilities.SurfaceRemove,
            NegotiatedApiMinor = DaemonHandshake.SurfaceRemovalApiMinor,
        };
        DaemonHandshake.OffersFeature(
                removal,
                DaemonCapabilities.SurfaceRemove,
                DaemonHandshake.SurfaceRemovalApiMinor)
            .Should().BeTrue();
        DaemonHandshake.OffersFeature(
                removal with
                {
                    NegotiatedApiMinor = DaemonHandshake.SurfaceRemovalApiMinor - 1,
                },
                DaemonCapabilities.SurfaceRemove,
                DaemonHandshake.SurfaceRemovalApiMinor)
            .Should().BeFalse();
        DaemonHandshake.OffersFeature(
                preview,
                DaemonCapabilities.SurfaceRemove,
                DaemonHandshake.SurfaceRemovalApiMinor)
            .Should().BeFalse();

        var form = response with
        {
            Capabilities = response.Capabilities | DaemonCapabilities.SurfaceForm,
            NegotiatedApiMinor = DaemonHandshake.SurfaceFormApiMinor,
        };
        DaemonHandshake.OffersFeature(
                form,
                DaemonCapabilities.SurfaceForm,
                DaemonHandshake.SurfaceFormApiMinor)
            .Should().BeTrue();
        DaemonHandshake.OffersFeature(
                form with { NegotiatedApiMinor = DaemonHandshake.SurfaceFormApiMinor - 1 },
                DaemonCapabilities.SurfaceForm,
                DaemonHandshake.SurfaceFormApiMinor)
            .Should().BeFalse();
        DaemonHandshake.OffersFeature(
                response,
                DaemonCapabilities.SurfaceForm,
                DaemonHandshake.SurfaceFormApiMinor)
            .Should().BeFalse();

        var exchange = response with
        {
            Capabilities = response.Capabilities | DaemonCapabilities.SurfaceExchange,
            NegotiatedApiMinor = DaemonHandshake.SurfaceExchangeApiMinor,
        };
        DaemonHandshake.OffersFeature(
                exchange,
                DaemonCapabilities.SurfaceExchange,
                DaemonHandshake.SurfaceExchangeApiMinor)
            .Should().BeTrue();
        DaemonHandshake.OffersFeature(
                exchange with { NegotiatedApiMinor = DaemonHandshake.SurfaceExchangeApiMinor - 1 },
                DaemonCapabilities.SurfaceExchange,
                DaemonHandshake.SurfaceExchangeApiMinor)
            .Should().BeFalse();
        DaemonHandshake.OffersFeature(
                response,
                DaemonCapabilities.SurfaceExchange,
                DaemonHandshake.SurfaceExchangeApiMinor)
            .Should().BeFalse();
    }

    [Fact]
    public void Api_minor_negotiation_uses_the_lower_supported_minor()
    {
        DaemonHandshake.NegotiateApiMinor(0, 0).Should().Be(0);
        DaemonHandshake.NegotiateApiMinor(3, 5).Should().Be(3);
        DaemonHandshake.NegotiateApiMinor(5, 3).Should().Be(3);

        var negative = () => DaemonHandshake.NegotiateApiMinor(-1, 0);
        negative.Should().Throw<ArgumentOutOfRangeException>();
        var negativeServer = () => DaemonHandshake.NegotiateApiMinor(0, -1);
        negativeServer.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Catalog_mismatch_is_a_resync_signal_not_a_handshake_refusal()
    {
        var request = ProtocolTestData.HelloRequest();
        var response = ProtocolTestData.HelloResponse();
        DaemonHandshake.MatchesExpectedCatalog(request, response).Should().BeTrue();

        var unpinned = request with
        {
            ExpectedCatalogGeneration = null,
            ExpectedCatalogDigest = null,
            ExpectedTrustMode = null,
        };
        DaemonHandshake.MatchesExpectedCatalog(unpinned, response).Should().BeTrue();

        DaemonHandshake.MatchesExpectedCatalog(
                request with { ExpectedCatalogGeneration = "other" }, response)
            .Should().BeFalse();
        DaemonHandshake.MatchesExpectedCatalog(
                request with { ExpectedCatalogDigest = "other" }, response)
            .Should().BeFalse();
        DaemonHandshake.MatchesExpectedCatalog(
                request with { ExpectedTrustMode = "pinned" }, response)
            .Should().BeFalse();

        DaemonHandshake.MatchesResumeEpoch(request, response).Should().BeTrue();
        DaemonHandshake.MatchesResumeEpoch(
            request with { ResumeDaemonEpoch = "epoch-old" }, response)
            .Should().BeFalse();
        DaemonHandshake.MatchesResumeEpoch(
            request with { ResumeDaemonEpoch = null }, response)
            .Should().BeTrue("an omitted resume epoch never requests a stale check");
    }

    [Fact]
    public void Hello_request_defaults_are_additive_and_request_capabilities_default_to_none()
    {
        var request = new HelloRequest(
            "token",
            DaemonWire.WireVersion,
            ApplicationApiVersion.Major,
            ApplicationApiVersion.Minor,
            "client",
            "1.0",
            "4");

        request.RequiredCapabilities.Should().Be(DaemonCapabilities.None);
        request.ExpectedCatalogGeneration.Should().BeNull();
        request.ExpectedCatalogDigest.Should().BeNull();
        request.ExpectedTrustMode.Should().BeNull();
        request.ResumeDaemonEpoch.Should().BeNull();
    }

    [Fact]
    public void Error_codes_have_the_stable_daemon_literals_and_no_duplicates()
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [nameof(DaemonErrorCodes.Unavailable)] = "daemon.unavailable",
            [nameof(DaemonErrorCodes.Unauthorized)] = "daemon.unauthorized",
            [nameof(DaemonErrorCodes.ProtocolMismatch)] = "daemon.protocol-mismatch",
            [nameof(DaemonErrorCodes.ApiIncompatible)] = "daemon.api-incompatible",
            [nameof(DaemonErrorCodes.CapabilityUnsupported)] = "daemon.capability-unsupported",
            [nameof(DaemonErrorCodes.FrameTooLarge)] = "daemon.frame-too-large",
            [nameof(DaemonErrorCodes.FrameMalformed)] = "daemon.frame-malformed",
            [nameof(DaemonErrorCodes.Overloaded)] = "daemon.overloaded",
            [nameof(DaemonErrorCodes.ShuttingDown)] = "daemon.shutting-down",
            [nameof(DaemonErrorCodes.ReloadRequired)] = "daemon.reload-required",
            [nameof(DaemonErrorCodes.RestartRequired)] = "daemon.restart-required",
            [nameof(DaemonErrorCodes.UnsupportedMethod)] = "daemon.unsupported-method",
            [nameof(DaemonErrorCodes.ConnectionClosed)] = "daemon.connection-closed",
            [nameof(DaemonErrorCodes.Busy)] = "daemon.busy",
            [nameof(DaemonErrorCodes.Cancelled)] = "daemon.cancelled",
            [nameof(DaemonErrorCodes.ModuleContractMismatch)] = "module.contract-mismatch",
        };
        var actual = typeof(DaemonErrorCodes)
            .GetFields(System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .ToDictionary(
                field => field.Name,
                field => (string)field.GetRawConstantValue()!,
                StringComparer.Ordinal);

        actual.Should().BeEquivalentTo(expected);
        actual.Values.Should().OnlyHaveUniqueItems();
        DaemonErrorCodes.Busy.Should().Be("daemon.busy");
    }

    [Fact]
    public void Limits_match_the_documented_bounds_and_per_kind_payload_ceilings()
    {
        DaemonLimits.MaxFrameBytes.Should().Be(8 * 1024 * 1024);
        DaemonLimits.MaxControlFrameBytes.Should().Be(64 * 1024);
        DaemonLimits.MaxCallFrameBytes.Should().Be(1024 * 1024);
        DaemonLimits.MaxOutcomeEnvelopeBytes.Should().Be(64 * 1024);
        DaemonLimits.MaxOperationOutcomeReplyBytes.Should().Be(
            DaemonLimits.MaxCallFrameBytes + DaemonLimits.MaxOutcomeEnvelopeBytes);
        DaemonLimits.MaxLogLineUtf8Bytes.Should().Be(16 * 1024);
        DaemonLimits.MaxTerminalResultBytes.Should().Be(1024 * 1024);
        DaemonLimits.MaxEventHistory.Should().Be(512);
        DaemonLimits.MaxRetainedOperations.Should().Be(256);
        DaemonLimits.MaxConcurrentCallsPerConnection.Should().Be(32);
        DaemonLimits.MaxStreamsPerConnection.Should().Be(16);
        DaemonLimits.MaxConnections.Should().Be(16);
        DaemonLimits.MaxStreamQueueFrames.Should().Be(256);
        DaemonLimits.MaxStreamQueueBytes.Should().Be(4 * 1024 * 1024);
        DaemonLimits.MaxConnectionWriteQueueFrames.Should().Be(512);
        DaemonLimits.MaxConnectionWriteQueueBytes.Should().Be(8 * 1024 * 1024);
        DaemonLimits.MaxResyncCursorTokenChars.Should().Be(256);
        DaemonLimits.MaxResyncAcknowledgementsPerWindow.Should().Be(64);
        DaemonLimits.ResyncAcknowledgementWindow.Should().Be(TimeSpan.FromSeconds(10));
        DaemonLimits.HandshakeTimeout.Should().Be(TimeSpan.FromSeconds(10));
        DaemonLimits.PingInterval.Should().Be(TimeSpan.FromSeconds(30));
        DaemonLimits.WriteTimeout.Should().Be(TimeSpan.FromSeconds(10));

        foreach (var kind in new[]
                 {
                     DaemonFrameKind.Hello,
                     DaemonFrameKind.StreamControl,
                     DaemonFrameKind.Error,
                     DaemonFrameKind.Ping,
                     DaemonFrameKind.Pong,
                 })
        {
            DaemonLimits.MaxPayloadBytes(kind).Should().Be(DaemonLimits.MaxControlFrameBytes);
        }
        DaemonLimits.MaxPayloadBytes(DaemonFrameKind.Call).Should().Be(DaemonLimits.MaxCallFrameBytes);
        DaemonLimits.MaxPayloadBytes(DaemonFrameKind.Reply).Should().Be(
            DaemonLimits.MaxOperationOutcomeReplyBytes);
        DaemonLimits.MaxPayloadBytes(DaemonFrameKind.Event).Should().Be(DaemonLimits.MaxFrameBytes);

        var unknown = () => DaemonLimits.MaxPayloadBytes((DaemonFrameKind)0);
        unknown.Should().Throw<ArgumentOutOfRangeException>();
        // Boundary sanity check uses the invariant formatter the codec uses in details.
        DaemonLimits.MaxFrameBytes.ToString(CultureInfo.InvariantCulture).Should().Be("8388608");
    }
}
