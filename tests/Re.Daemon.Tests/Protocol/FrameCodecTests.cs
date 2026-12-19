using System.Text;
using System.Text.Json.Serialization.Metadata;
using FluentAssertions;
using Re.Application;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Tests.Protocol;

public sealed class FrameCodecTests
{
    [Fact]
    public void Header_encodes_the_golden_little_endian_layout()
    {
        var header = new DaemonFrameHeader(DaemonFrameKind.StreamControl, 0x01020304, 0x00000A0B);
        var bytes = new byte[DaemonFrameHeader.Size];

        header.Encode(bytes);

        bytes.Should().Equal(
            0x52, 0x4B, 0x44, 0x31,
            0x01,
            0x05,
            0x00,
            0x00,
            0x04, 0x03, 0x02, 0x01,
            0x0B, 0x0A, 0x00, 0x00);
        DaemonFrameHeader.Decode(bytes).Should().Be(header);
        DaemonFrameHeader.TryDecode(bytes, out var decoded, out var error)
            .Should().BeTrue();
        error.Should().BeNull();
        decoded.Should().Be(header);
        DaemonWire.Magic.Should().Be("RKD1");
        DaemonWire.WireVersion.Should().Be(1);
    }

    [Fact]
    public async Task Written_call_has_a_single_json_object_body_without_newline_framing()
    {
        var call = new GetSettingCall("theme");
        using var stream = new MemoryStream();

        await DaemonFrameCodec.WriteFrameAsync(stream, DaemonFrameKind.Call, 42, call);

        var bytes = stream.ToArray();
        bytes.Length.Should().BeGreaterThan(DaemonFrameHeader.Size);
        var header = DaemonFrameHeader.Decode(bytes.AsSpan(0, DaemonFrameHeader.Size));
        header.Kind.Should().Be(DaemonFrameKind.Call);
        header.CorrelationId.Should().Be(42);
        header.PayloadLength.Should().Be(bytes.Length - DaemonFrameHeader.Size);
        var body = bytes.AsSpan(DaemonFrameHeader.Size).ToArray();
        body[0].Should().Be((byte)'{');
        body[^1].Should().Be((byte)'}');
        body.Take(3).Should().NotEqual(new byte[] { 0xEF, 0xBB, 0xBF });
        var text = Encoding.UTF8.GetString(body);
        text.Should().Be("{\"type\":\"get-setting\",\"key\":\"theme\"}");
        text.Should().NotContain("\n").And.NotContain("\r");
        body.Should().NotContain((byte)0xEF);

        stream.Position = 0;
        var frame = await DaemonFrameCodec.ReadFrameAsync(
            stream, DaemonFrameKind.Call, DaemonProtocolJsonContext.Default.DaemonCall);
        frame.Should().NotBeNull();
        frame!.Header.Should().Be(header);
        frame.Payload.Should().BeOfType<GetSettingCall>().Which.Key.Should().Be("theme");
    }

    [Fact]
    public async Task Header_and_body_readers_match_the_combined_frame_reader()
    {
        var call = new SetSettingCall(
            "theme", "dark", new ConsentGrant(Granted: [EffectKind.Write]));
        using var stream = new MemoryStream();
        await DaemonFrameCodec.WriteFrameAsync(stream, DaemonFrameKind.Call, 7, call);
        stream.Position = 0;

        var header = await DaemonFrameCodec.ReadHeaderAsync(stream);
        header.Should().NotBeNull();
        var payload = await DaemonFrameCodec.ReadBodyAsync(
            stream, header!.Value, DaemonProtocolJsonContext.Default.DaemonCall);

        header.Value.Kind.Should().Be(DaemonFrameKind.Call);
        header.Value.CorrelationId.Should().Be(7);
        payload.Should().BeOfType<SetSettingCall>().Which.Should().BeEquivalentTo(call);
    }

    [Fact]
    public async Task Clean_end_of_stream_returns_null_between_frames()
    {
        using var stream = new MemoryStream();

        (await DaemonFrameCodec.ReadHeaderAsync(stream)).Should().BeNull();
        (await DaemonFrameCodec.ReadFrameAsync(
            stream, DaemonFrameKind.Call, DaemonProtocolJsonContext.Default.DaemonCall))
            .Should().BeNull();
    }

    [Fact]
    public async Task Every_frame_kind_dispatches_to_its_closed_payload_root()
    {
        var hello = ProtocolTestData.HelloRequest();
        var helloRoundTrip = await RoundTripAsync(
            DaemonFrameKind.Hello, 0, hello, DaemonProtocolJsonContext.Default.HelloRequest);
        helloRoundTrip.Payload.Should().BeEquivalentTo(hello);

        var helloResponse = ProtocolTestData.HelloResponse();
        var responseRoundTrip = await RoundTripAsync(
            DaemonFrameKind.Hello, 0, helloResponse, DaemonProtocolJsonContext.Default.HelloResponse);
        responseRoundTrip.Payload.Should().BeEquivalentTo(helloResponse);

        var call = new GetSettingCall("theme");
        var callRoundTrip = await RoundTripAsync(
            DaemonFrameKind.Call, 1, call, DaemonProtocolJsonContext.Default.DaemonCall);
        callRoundTrip.Payload.Should().BeOfType<GetSettingCall>().Which.Should().BeEquivalentTo(call);

        var reply = new StreamOpenedReply(3);
        var replyRoundTrip = await RoundTripAsync(
            DaemonFrameKind.Reply, 1, reply, DaemonProtocolJsonContext.Default.DaemonReply);
        replyRoundTrip.Payload.Should().BeOfType<StreamOpenedReply>().Which.Should().Be(reply);

        var streamEvent = new OperationStreamEvent(
            new OperationLogEvent("op-1", 1, ProtocolTestData.At, "info", "line"));
        var eventRoundTrip = await RoundTripAsync(
            DaemonFrameKind.Event, 2, streamEvent, DaemonProtocolJsonContext.Default.DaemonStreamEvent);
        eventRoundTrip.Payload.Should().BeOfType<OperationStreamEvent>()
            .Which.Event.Should().BeOfType<OperationLogEvent>()
            .Which.Message.Should().Be("line");

        var control = new StreamCancel();
        var controlRoundTrip = await RoundTripAsync(
            DaemonFrameKind.StreamControl,
            2,
            control,
            DaemonProtocolJsonContext.Default.DaemonStreamControl);
        controlRoundTrip.Payload.Should().BeOfType<StreamCancel>();

        var error = new ApiError(
            DaemonErrorCodes.UnsupportedMethod,
            "unknown method",
            new Dictionary<string, string> { ["method"] = "nope" });
        var errorRoundTrip = await RoundTripAsync(
            DaemonFrameKind.Error, 0, error, DaemonProtocolJsonContext.Default.ApiError);
        errorRoundTrip.Payload.Should().BeEquivalentTo(error);
        errorRoundTrip.Header.CorrelationId.Should().Be(0);

        var ping = new PingCall(99);
        var pingRoundTrip = await RoundTripAsync(
            DaemonFrameKind.Ping, 0, ping, DaemonProtocolJsonContext.Default.PingCall);
        pingRoundTrip.Payload.Should().Be(ping);

        var pong = new PongReply(99);
        var pongRoundTrip = await RoundTripAsync(
            DaemonFrameKind.Pong, 0, pong, DaemonProtocolJsonContext.Default.PongReply);
        pongRoundTrip.Payload.Should().Be(pong);
    }

    private static async Task<DaemonFrame<T>> RoundTripAsync<T>(
        DaemonFrameKind kind,
        uint correlationId,
        object payload,
        JsonTypeInfo<T> typeInfo)
        where T : notnull
    {
        using var stream = new MemoryStream();
        await DaemonFrameCodec.WriteFrameAsync(stream, kind, correlationId, payload);
        stream.Position = 0;
        var frame = await DaemonFrameCodec.ReadFrameAsync(stream, kind, typeInfo);
        frame.Should().NotBeNull();
        frame!.Header.Kind.Should().Be(kind);
        frame.Header.CorrelationId.Should().Be(correlationId);
        return frame;
    }
}
