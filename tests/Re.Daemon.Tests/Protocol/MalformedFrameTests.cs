using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization.Metadata;
using FluentAssertions;
using Re.Application;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Tests.Protocol;

public sealed class MalformedFrameTests
{
    [Fact]
    public async Task Truncated_headers_are_malformed_with_the_read_byte_count()
    {
        var header = RawHeader(DaemonFrameKind.Hello, 0, 2);
        for (var length = 1; length < DaemonFrameHeader.Size; length++)
        {
            using var stream = new MemoryStream(header[..length]);
            var error = await CaptureAsync(async () =>
                await DaemonFrameCodec.ReadHeaderAsync(stream));
            error.Code.Should().Be(DaemonErrorCodes.FrameMalformed);
            error.Error.Message.Should().Contain("header");
            error.Error.Details!["readHeaderBytes"].Should().Be(
                length.ToString(CultureInfo.InvariantCulture));
        }

        var decode = () => DaemonFrameHeader.Decode(header.AsSpan(0, 8));
        decode.Should().Throw<DaemonProtocolException>()
            .Which.Code.Should().Be(DaemonErrorCodes.FrameMalformed);
    }

    [Fact]
    public async Task Truncated_bodies_are_malformed_with_frame_details()
    {
        var header = RawHeader(DaemonFrameKind.Call, 7, 100);
        var partial = Encoding.UTF8.GetBytes("{\"type\":");
        var frame = new byte[header.Length + partial.Length];
        header.CopyTo(frame, 0);
        partial.CopyTo(frame, header.Length);

        using var stream = new MemoryStream(frame);
        var error = await CaptureAsync(async () =>
            await DaemonFrameCodec.ReadFrameAsync(
                stream, DaemonFrameKind.Call, DaemonProtocolJsonContext.Default.DaemonCall));

        error.Code.Should().Be(DaemonErrorCodes.FrameMalformed);
        error.Error.Message.Should().Contain("body");
        error.Error.Details.Should().ContainKey("frameKind").WhoseValue.Should().Be("2");
        error.Error.Details.Should().ContainKey("correlationId").WhoseValue.Should().Be("7");
        error.Error.Details.Should().ContainKey("expectedBodyBytes").WhoseValue.Should().Be("100");
    }

    [Fact]
    public async Task Empty_null_non_object_and_bom_bodies_are_rejected()
    {
        var emptyError = await ReadCallBodyErrorAsync([]);
        emptyError.Code.Should().Be(DaemonErrorCodes.FrameMalformed);
        emptyError.Error.Message.Should().Contain("empty");

        foreach (var body in new[]
                 {
                     "null",
                     "[]",
                     "\"text\"",
                     "123",
                     "   ",
                 })
        {
            var error = await ReadCallBodyErrorAsync(Encoding.UTF8.GetBytes(body));
            error.Code.Should().Be(DaemonErrorCodes.FrameMalformed, "body {0}", body);
        }

        var bomBody = new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(Encoding.UTF8.GetBytes("{\"type\":\"get-settings\"}"))
            .ToArray();
        var bomError = await ReadCallBodyErrorAsync(bomBody);
        bomError.Code.Should().Be(DaemonErrorCodes.FrameMalformed);
        bomError.Error.Message.Should().Contain("byte-order mark");

        var invalidUtf8 = new byte[] { (byte)'{', 0xFF, (byte)'}' };
        var utf8Error = await ReadCallBodyErrorAsync(invalidUtf8);
        utf8Error.Code.Should().Be(DaemonErrorCodes.FrameMalformed);
    }

    [Fact]
    public async Task Unknown_discriminators_and_wrong_union_payloads_are_malformed()
    {
        foreach (var body in new[]
                 {
                     "{\"type\":\"does-not-exist\"}",
                     "{}",
                     "{\"type\":42}",
                     "{\"type\":\"overview\"}",
                 })
        {
            var error = await ReadCallBodyErrorAsync(Encoding.UTF8.GetBytes(body));
            error.Code.Should().Be(DaemonErrorCodes.FrameMalformed, "body {0}", body);
        }
    }

    [Fact]
    public async Task Trailing_json_tokens_and_trailing_garbage_are_rejected()
    {
        var trailingToken = await ReadCallBodyErrorAsync(Encoding.UTF8.GetBytes(
            "{\"type\":\"get-setting\",\"key\":\"theme\"}{}"));
        trailingToken.Code.Should().Be(DaemonErrorCodes.FrameMalformed);
        trailingToken.Error.Message.Should().Contain("trailing");

        var trailingGarbage = await ReadCallBodyErrorAsync(Encoding.UTF8.GetBytes(
            "{\"type\":\"get-setting\",\"key\":\"theme\"}xyz"));
        trailingGarbage.Code.Should().Be(DaemonErrorCodes.FrameMalformed);

        var trailingSecondValue = await ReadCallBodyErrorAsync(Encoding.UTF8.GetBytes(
            "{\"type\":\"get-setting\",\"key\":\"theme\"} true"));
        trailingSecondValue.Code.Should().Be(DaemonErrorCodes.FrameMalformed);
        trailingSecondValue.Error.Message.Should().Contain("trailing");

        foreach (var padded in new[]
                 {
                     "{\"type\":\"get-setting\",\"key\":\"theme\"}\n",
                     "{\"type\":\"get-setting\",\"key\":\"theme\"} ",
                     " \n{\"type\":\"get-setting\",\"key\":\"theme\"}",
                 })
        {
            var paddedError = await ReadCallBodyErrorAsync(Encoding.UTF8.GetBytes(padded));
            paddedError.Code.Should().Be(DaemonErrorCodes.FrameMalformed, "padded body");
        }
    }

    [Fact]
    public void Header_fields_map_to_distinct_protocol_and_malformed_diagnostics()
    {
        var valid = RawHeader(DaemonFrameKind.Hello, 0, 2);

        var badMagic = valid.ToArray();
        badMagic[3] = (byte)'2';
        AssertHeaderError(badMagic, DaemonErrorCodes.ProtocolMismatch, "magic");

        var badVersion = valid.ToArray();
        badVersion[4] = 2;
        AssertHeaderError(badVersion, DaemonErrorCodes.ProtocolMismatch, "wire version");

        var badFlags = valid.ToArray();
        badFlags[6] = 1;
        AssertHeaderError(badFlags, DaemonErrorCodes.ProtocolMismatch, "flags");

        var badReserved = valid.ToArray();
        badReserved[7] = 1;
        AssertHeaderError(badReserved, DaemonErrorCodes.ProtocolMismatch, "reserved");

        AssertHeaderError(
            RawHeader((DaemonFrameKind)0, 0, 2),
            DaemonErrorCodes.FrameMalformed,
            "unknown frame kind");
        AssertHeaderError(
            RawHeader((DaemonFrameKind)9, 0, 2),
            DaemonErrorCodes.FrameMalformed,
            "unknown frame kind");

        foreach (var kind in new[]
                 {
                     DaemonFrameKind.Hello,
                     DaemonFrameKind.Ping,
                     DaemonFrameKind.Pong,
                 })
        {
            AssertHeaderError(
                RawHeader(kind, 1, 2),
                DaemonErrorCodes.FrameMalformed,
                "correlation id 0");
        }
        foreach (var kind in new[]
                 {
                     DaemonFrameKind.Call,
                     DaemonFrameKind.Reply,
                     DaemonFrameKind.Event,
                     DaemonFrameKind.StreamControl,
                 })
        {
            AssertHeaderError(
                RawHeader(kind, 0, 2),
                DaemonErrorCodes.FrameMalformed,
                "nonzero");
        }

        DaemonFrameHeader.TryDecode(badVersion, out _, out var tryError)
            .Should().BeFalse();
        tryError!.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
    }

    [Fact]
    public async Task Oversized_header_lengths_are_rejected_at_the_header_boundary_before_body_read()
    {
        foreach (var kind in Enum.GetValues<DaemonFrameKind>())
        {
            var limit = DaemonLimits.MaxPayloadBytes(kind);
            var atLimit = RawHeader(kind, CorrelationFor(kind), (uint)limit);
            var decoded = DaemonFrameHeader.Decode(atLimit);
            decoded.PayloadLength.Should().Be(limit);

            var atLimitStream = new MemoryStream(atLimit);
            var header = await DaemonFrameCodec.ReadHeaderAsync(atLimitStream);
            header.Should().NotBeNull();
            atLimitStream.Position.Should().Be(DaemonFrameHeader.Size,
                "the header read must stop before the body for {0}", kind);

            var overLimit = RawHeader(kind, CorrelationFor(kind), (uint)(limit + 1));
            using var overStream = new MemoryStream(overLimit);
            var error = await CaptureAsync(async () =>
                await DaemonFrameCodec.ReadHeaderAsync(overStream));
            error.Code.Should().Be(DaemonErrorCodes.FrameTooLarge, "kind {0}", kind);
            error.Error.Details!["payloadLength"].Should().Be(
                (limit + 1).ToString(CultureInfo.InvariantCulture));
            error.Error.Details["limit"].Should().Be(
                limit.ToString(CultureInfo.InvariantCulture));
            overStream.Position.Should().Be(DaemonFrameHeader.Size,
                "no body bytes may be requested for an oversized {0} frame", kind);
        }

        var huge = RawHeader(DaemonFrameKind.Call, 1, uint.MaxValue);
        using var hugeStream = new MemoryStream(huge);
        var hugeError = await CaptureAsync(async () =>
            await DaemonFrameCodec.ReadHeaderAsync(hugeStream));
        hugeError.Code.Should().Be(DaemonErrorCodes.FrameTooLarge);
        hugeError.Error.Details!["payloadLength"].Should().Be(
            uint.MaxValue.ToString(CultureInfo.InvariantCulture));
        hugeStream.Position.Should().Be(DaemonFrameHeader.Size);

        var negativeHeader = new DaemonFrameHeader(DaemonFrameKind.Call, 1, -1);
        var encode = () => negativeHeader.Encode(new byte[DaemonFrameHeader.Size]);
        encode.Should().Throw<DaemonProtocolException>()
            .Which.Code.Should().Be(DaemonErrorCodes.FrameMalformed);
    }

    [Fact]
    public async Task Control_and_regular_frame_limits_are_enforced_on_write_and_post_decode()
    {
        var largePadding = new string('a', DaemonLimits.MaxControlFrameBytes + 1024);
        var controlCallBody = Encoding.UTF8.GetBytes(
            "{\"type\":\"status\",\"padding\":\"" + largePadding + "\"}");
        var controlFrame = FrameBytes(DaemonFrameKind.Call, 5, controlCallBody);
        using (var stream = new MemoryStream(controlFrame))
        {
            var error = await CaptureAsync(async () =>
                await DaemonFrameCodec.ReadFrameAsync(
                    stream, DaemonFrameKind.Call, DaemonProtocolJsonContext.Default.DaemonCall));
            error.Code.Should().Be(DaemonErrorCodes.FrameTooLarge);
            error.Error.Details!["limit"].Should().Be(
                DaemonLimits.MaxControlFrameBytes.ToString(CultureInfo.InvariantCulture));
        }

        var controlReplyBody = Encoding.UTF8.GetBytes(
            "{\"type\":\"control-ok\",\"padding\":\"" + largePadding + "\"}");
        var controlReply = FrameBytes(DaemonFrameKind.Reply, 5, controlReplyBody);
        using (var stream = new MemoryStream(controlReply))
        {
            var error = await CaptureAsync(async () =>
                await DaemonFrameCodec.ReadFrameAsync(
                    stream, DaemonFrameKind.Reply, DaemonProtocolJsonContext.Default.DaemonReply));
            error.Code.Should().Be(DaemonErrorCodes.FrameTooLarge);
            error.Error.Details!["limit"].Should().Be(
                DaemonLimits.MaxControlFrameBytes.ToString(CultureInfo.InvariantCulture));
        }

        using (var stream = new MemoryStream())
        {
            var oversizedHello = new HelloRequest(
                new string('a', 70_000),
                DaemonWire.WireVersion,
                1,
                0,
                "client",
                "1.0",
                "4");
            var act = async () =>
                await DaemonFrameCodec.WriteFrameAsync(
                    stream, DaemonFrameKind.Hello, 0, oversizedHello);
            var error = await CaptureAsync(act);
            error.Code.Should().Be(DaemonErrorCodes.FrameTooLarge);
            error.Error.Details!["limit"].Should().Be(
                DaemonLimits.MaxControlFrameBytes.ToString(CultureInfo.InvariantCulture));
            stream.Length.Should().Be(0, "oversized frames are refused before writing a header");
        }

        using (var stream = new MemoryStream())
        {
            var oversizedCall = new SetSettingCall(
                "key",
                new string('x', DaemonLimits.MaxCallFrameBytes),
                new ConsentGrant(Granted: [EffectKind.Write]));
            var act = async () =>
                await DaemonFrameCodec.WriteFrameAsync(
                    stream, DaemonFrameKind.Call, 1, oversizedCall);
            var error = await CaptureAsync(act);
            error.Code.Should().Be(DaemonErrorCodes.FrameTooLarge);
            error.Error.Details!["limit"].Should().Be(
                DaemonLimits.MaxCallFrameBytes.ToString(CultureInfo.InvariantCulture));
            stream.Length.Should().Be(0);
        }
    }

    [Fact]
    public async Task Kind_mismatch_and_payload_type_mismatch_are_rejected_without_reading_the_body()
    {
        var header = RawHeader(DaemonFrameKind.Reply, 2, 100);
        using (var stream = new MemoryStream(header))
        {
            var error = await CaptureAsync(async () =>
                await DaemonFrameCodec.ReadFrameAsync(
                    stream, DaemonFrameKind.Call, DaemonProtocolJsonContext.Default.DaemonCall));
            error.Code.Should().Be(DaemonErrorCodes.FrameMalformed);
            error.Error.Message.Should().Contain("frame kind");
            stream.Position.Should().Be(DaemonFrameHeader.Size);
        }

        using var output = new MemoryStream();
        var wrongCall = async () =>
            await DaemonFrameCodec.WriteFrameAsync(
                output, DaemonFrameKind.Call, 1, new HelloRequest("t", 1, 1, 0, "c", "1", "4"));
        await wrongCall.Should().ThrowAsync<ArgumentException>();
        var wrongReply = async () =>
            await DaemonFrameCodec.WriteFrameAsync(
                output, DaemonFrameKind.Reply, 1, new GetSettingCall("key"));
        await wrongReply.Should().ThrowAsync<ArgumentException>();
        var wrongEvent = async () =>
            await DaemonFrameCodec.WriteFrameAsync(
                output,
                DaemonFrameKind.Event,
                1,
                new ApiError(DaemonErrorCodes.Overloaded, "busy"));
        await wrongEvent.Should().ThrowAsync<ArgumentException>();
        var nullPayload = async () =>
            await DaemonFrameCodec.WriteFrameAsync(
                output, DaemonFrameKind.Ping, 0, null!);
        await nullPayload.Should().ThrowAsync<ArgumentNullException>();
        var unknownKind = async () =>
            await DaemonFrameCodec.WriteFrameAsync(
                output, (DaemonFrameKind)0, 1, new GetSettingCall("key"));
        await unknownKind.Should().ThrowAsync<DaemonProtocolException>();
        output.Length.Should().Be(0);
    }

    [Fact]
    public async Task Duplicate_unknown_and_defaulted_json_properties_follow_the_source_generated_reader()
    {
        using (var stream = new MemoryStream(FrameBytes(
                   DaemonFrameKind.Call,
                   1,
                   Encoding.UTF8.GetBytes(
                       "{\"type\":\"get-setting\",\"key\":\"first\",\"key\":\"second\"}"))))
        {
            var frame = await DaemonFrameCodec.ReadFrameAsync(
                stream, DaemonFrameKind.Call, DaemonProtocolJsonContext.Default.DaemonCall);
            frame!.Payload.Should().BeOfType<GetSettingCall>().Which.Key.Should().Be("second");
        }

        using (var stream = new MemoryStream(FrameBytes(
                   DaemonFrameKind.Call,
                   1,
                   Encoding.UTF8.GetBytes(
                       "{\"type\":\"get-setting\",\"key\":\"theme\",\"ignored\":1}"))))
        {
            var frame = await DaemonFrameCodec.ReadFrameAsync(
                stream, DaemonFrameKind.Call, DaemonProtocolJsonContext.Default.DaemonCall);
            frame!.Payload.Should().BeOfType<GetSettingCall>().Which.Key.Should().Be("theme");
        }

        using (var stream = new MemoryStream(FrameBytes(
                   DaemonFrameKind.Call,
                   1,
                   Encoding.UTF8.GetBytes("{\"type\":\"get-overview\"}"))))
        {
            var frame = await DaemonFrameCodec.ReadFrameAsync(
                stream, DaemonFrameKind.Call, DaemonProtocolJsonContext.Default.DaemonCall);
            frame!.Payload.Should().BeOfType<GetOverviewCall>().Which.Query.Should().BeNull();
        }
    }

    [Fact]
    public async Task Missing_and_null_required_dto_members_are_rejected_as_malformed()
    {
        var callCases = new[]
        {
            "{\"type\":\"get-setting\"}",
            "{\"type\":\"get-setting\",\"key\":null}",
            "{\"type\":\"watch-operation\",\"operationId\":\"op-1\"}",
            "{\"type\":\"watch-operation\",\"operationId\":\"op-1\",\"afterSequence\":null}",
            "{\"type\":\"query-targets\"}",
            "{\"type\":\"query-targets\",\"query\":null}",
            "{\"type\":\"stop\",\"graceSeconds\":10}",
            "{\"type\":\"stop\",\"graceSeconds\":10,\"cancelActive\":null}",
            "{\"type\":\"get-operation-outcome\",\"operationId\":\"op-1\"}",
            "{\"type\":\"get-module\"}",
            "{\"type\":\"get-module\",\"moduleId\":null}",
            "{\"type\":\"query-modules\",\"query\":{\"includeHealth\":null}}",
        };
        foreach (var body in callCases)
        {
            var error = await ReadBodyErrorAsync(
                DaemonFrameKind.Call,
                1,
                body,
                DaemonProtocolJsonContext.Default.DaemonCall);
            AssertMalformed(error, body);
        }

        var replyCases = new[]
        {
            "{\"type\":\"operation-outcome\"}",
            "{\"type\":\"operation-outcome\",\"found\":true,\"status\":2}",
            "{\"type\":\"operation-outcome\",\"found\":true,\"status\":2,\"diagnostics\":null}",
            "{\"type\":\"operation-outcome\",\"found\":true,\"status\":2,\"diagnostics\":[],\"value\":{\"type\":\"string\"}}",
            "{\"type\":\"operation-outcome\",\"found\":true,\"status\":2,\"diagnostics\":[],\"value\":{\"type\":\"string\",\"value\":null}}",
            "{\"type\":\"operation-outcome\",\"found\":true,\"status\":2,\"diagnostics\":[],\"error\":{\"code\":\"daemon.overloaded\"}}",
            "{\"type\":\"stream-opened\"}",
            "{\"type\":\"stream-opened\",\"streamId\":null}",
            "{\"type\":\"reload\"}",
            "{\"type\":\"overview\"}",
            "{\"type\":\"modules\"}",
            "{\"type\":\"module-detail\",\"value\":null}",
            "{\"type\":\"module-registry\"}",
        };
        foreach (var body in replyCases)
        {
            var error = await ReadBodyErrorAsync(
                DaemonFrameKind.Reply,
                1,
                body,
                DaemonProtocolJsonContext.Default.DaemonReply);
            AssertMalformed(error, body);
        }

        var eventCases = new[]
        {
            "{\"type\":\"operation\"}",
            "{\"type\":\"operation\",\"event\":null}",
            "{\"type\":\"state\"}",
            "{\"type\":\"state\",\"event\":null}",
        };
        foreach (var body in eventCases)
        {
            var error = await ReadBodyErrorAsync(
                DaemonFrameKind.Event,
                1,
                body,
                DaemonProtocolJsonContext.Default.DaemonStreamEvent);
            AssertMalformed(error, body);
        }

        var controlCases = new[]
        {
            "{\"type\":\"error\"}",
            "{\"type\":\"error\",\"error\":null}",
            "{\"type\":\"error\",\"error\":{}}",
            "{\"type\":\"error\",\"error\":{\"code\":\"daemon.overloaded\"}}",
            "{\"type\":\"error\",\"error\":{\"code\":null,\"message\":\"busy\"}}",
        };
        foreach (var body in controlCases)
        {
            var error = await ReadBodyErrorAsync(
                DaemonFrameKind.StreamControl,
                1,
                body,
                DaemonProtocolJsonContext.Default.DaemonStreamControl);
            AssertMalformed(error, body);
        }

        foreach (var body in new[]
                 {
                     "{}",
                     "{\"code\":\"daemon.overloaded\"}",
                     "{\"message\":\"busy\"}",
                     "{\"code\":null,\"message\":\"busy\"}",
                     "{\"code\":\"daemon.overloaded\",\"message\":null}",
                 })
        {
            var error = await ReadBodyErrorAsync(
                DaemonFrameKind.Error,
                0,
                body,
                DaemonProtocolJsonContext.Default.ApiError);
            AssertMalformed(error, body);
        }

        foreach (var body in new[] { "{}", "{\"nonce\":null}", "{\"nonce\":\"5\"}" })
        {
            var pingError = await ReadBodyErrorAsync(
                DaemonFrameKind.Ping, 0, body, DaemonProtocolJsonContext.Default.PingCall);
            AssertMalformed(pingError, body);
            var pongError = await ReadBodyErrorAsync(
                DaemonFrameKind.Pong, 0, body, DaemonProtocolJsonContext.Default.PongReply);
            AssertMalformed(pongError, body);
        }
        var zeroPing = await ReadBodyAsync(
            DaemonFrameKind.Ping, 0, "{\"nonce\":0}", DaemonProtocolJsonContext.Default.PingCall);
        zeroPing.Nonce.Should().Be(0);

        var validHello = await ReadBodyAsync(
            DaemonFrameKind.Hello,
            0,
            "{\"token\":\"\",\"clientNonce\":\"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\","
            + "\"clientProof\":\"proof\",\"wireVersion\":1,\"apiMajor\":1,\"apiMinor\":0,"
            + "\"clientId\":\"c\",\"clientVersion\":\"1\",\"moduleContractVersion\":\"4\"}",
            DaemonProtocolJsonContext.Default.HelloRequest);
        validHello.Token.Should().BeEmpty();
        validHello.ClientNonce.Should().HaveLength(DaemonHandshake.NonceHexLength);
        validHello.ClientProof.Should().Be("proof");
        validHello.RequiredCapabilities.Should().Be(DaemonCapabilities.None);

        foreach (var body in new[]
                 {
                     "{}",
                     "{\"token\":\"abc\"}",
                     "{\"token\":null,\"wireVersion\":1,\"apiMajor\":1,\"apiMinor\":0,"
                     + "\"clientId\":\"c\",\"clientVersion\":\"1\",\"moduleContractVersion\":\"4\"}",
                 })
        {
            var helloError = await ReadBodyErrorAsync(
                DaemonFrameKind.Hello,
                0,
                body,
                DaemonProtocolJsonContext.Default.HelloRequest);
            AssertMalformed(helloError, body);
        }
        var helloResponseError = await ReadBodyErrorAsync(
            DaemonFrameKind.Hello, 0, "{}", DaemonProtocolJsonContext.Default.HelloResponse);
        AssertMalformed(helloResponseError, "{}");
    }

    [Fact]
    public async Task Duplicate_type_discriminators_are_rejected_at_every_object_depth()
    {
        var duplicateBodies = new[]
        {
            "{\"type\":\"get-setting\",\"type\":\"get-setting\",\"key\":\"theme\"}",
            "{\"type\":\"get-setting\",\"type\":\"status\",\"key\":\"theme\"}",
            "{\"type\":\"get-setting\",\"key\":\"theme\",\"type\":\"get-setting\"}",
            "{\"type\":\"get-settings\",\"ignored\":{\"type\":\"a\",\"type\":\"b\"}}",
        };
        foreach (var body in duplicateBodies)
        {
            var error = await ReadBodyErrorAsync(
                DaemonFrameKind.Call,
                1,
                body,
                DaemonProtocolJsonContext.Default.DaemonCall);
            AssertMalformed(error, body);
            error.Error.Message.Should().Contain("duplicate 'type' property");
        }

        var nestedReplyDuplicate = await ReadBodyErrorAsync(
            DaemonFrameKind.Reply,
            1,
            "{\"type\":\"operation-outcome\",\"found\":true,\"status\":2,\"diagnostics\":[],"
            + "\"value\":{\"type\":\"string\",\"type\":\"string\",\"value\":\"x\"}}",
            DaemonProtocolJsonContext.Default.DaemonReply);
        AssertMalformed(nestedReplyDuplicate, "nested value discriminator");
        nestedReplyDuplicate.Error.Message.Should().Contain("duplicate 'type' property");
    }

    [Fact]
    public async Task Wrong_json_field_types_and_undefined_numeric_enums_are_handled_deterministically()
    {
        var wrongCallTypes = new[]
        {
            "{\"type\":\"get-setting\",\"key\":42}",
            "{\"type\":\"get-setting\",\"key\":[]}",
            "{\"type\":\"watch-operation\",\"operationId\":\"op-1\",\"afterSequence\":\"42\"}",
            "{\"type\":\"watch-operation\",\"operationId\":\"op-1\",\"afterSequence\":1.5}",
            "{\"type\":\"query-targets\",\"query\":\"not-an-object\"}",
            "{\"type\":\"stop\",\"graceSeconds\":true,\"cancelActive\":false}",
        };
        foreach (var body in wrongCallTypes)
        {
            var error = await ReadBodyErrorAsync(
                DaemonFrameKind.Call,
                1,
                body,
                DaemonProtocolJsonContext.Default.DaemonCall);
            AssertMalformed(error, body);
        }

        foreach (var body in new[]
                 {
                     "{\"type\":\"stream-opened\",\"streamId\":-1}",
                     "{\"type\":\"operation-outcome\",\"found\":true,\"status\":\"Succeeded\",\"diagnostics\":[]}",
                     "{\"type\":\"operation-outcome\",\"found\":true,\"status\":null,\"diagnostics\":[]}",
                 })
        {
            var error = await ReadBodyErrorAsync(
                DaemonFrameKind.Reply,
                1,
                body,
                DaemonProtocolJsonContext.Default.DaemonReply);
            AssertMalformed(error, body);
        }

        var wrongErrorType = await ReadBodyErrorAsync(
            DaemonFrameKind.Error,
            0,
            "{\"code\":42,\"message\":\"busy\"}",
            DaemonProtocolJsonContext.Default.ApiError);
        AssertMalformed(wrongErrorType, "error code wrong type");

        // Numeric enums are accepted as raw underlying values for additive forward compatibility.
        var unknownStatus = await ReadBodyAsync(
            DaemonFrameKind.Reply,
            1,
            "{\"type\":\"operation-outcome\",\"found\":true,\"status\":999,\"diagnostics\":[]}",
            DaemonProtocolJsonContext.Default.DaemonReply);
        var outcome = unknownStatus.Should().BeOfType<OperationOutcomeReply>().Which;
        outcome.Status.Should().Be((OperationStatus)999);
        Enum.IsDefined(outcome.Status).Should().BeFalse();

        var futureCapabilities = await ReadBodyAsync(
            DaemonFrameKind.Hello,
            0,
            "{\"token\":\"\",\"clientNonce\":\"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\","
            + "\"clientProof\":\"proof\",\"wireVersion\":1,\"apiMajor\":1,\"apiMinor\":0,"
            + "\"clientId\":\"c\",\"clientVersion\":\"1\",\"moduleContractVersion\":\"4\","
            + "\"requiredCapabilities\":1048576}",
            DaemonProtocolJsonContext.Default.HelloRequest);
        futureCapabilities.RequiredCapabilities.Should().Be((DaemonCapabilities)1048576);
    }

    private static void AssertMalformed(DaemonProtocolException error, string context)
    {
        error.Code.Should().Be(DaemonErrorCodes.FrameMalformed, "payload {0}", context);
    }

    private static uint CorrelationFor(DaemonFrameKind kind) =>
        kind is DaemonFrameKind.Hello or DaemonFrameKind.Ping or DaemonFrameKind.Pong
            or DaemonFrameKind.Error
            ? 0u
            : 1u;

    private static byte[] RawHeader(
        DaemonFrameKind kind,
        uint correlationId,
        uint payloadLength,
        byte wireVersion = 1,
        byte flags = 0,
        byte reserved = 0,
        string magic = "RKD1")
    {
        var bytes = new byte[DaemonFrameHeader.Size];
        Encoding.ASCII.GetBytes(magic, bytes.AsSpan(0, 4));
        bytes[4] = wireVersion;
        bytes[5] = (byte)kind;
        bytes[6] = flags;
        bytes[7] = reserved;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8, 4), correlationId);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12, 4), payloadLength);
        return bytes;
    }

    private static byte[] FrameBytes(DaemonFrameKind kind, uint correlationId, byte[] body)
    {
        var frame = new byte[DaemonFrameHeader.Size + body.Length];
        RawHeader(kind, correlationId, (uint)body.Length).CopyTo(frame, 0);
        body.CopyTo(frame, DaemonFrameHeader.Size);
        return frame;
    }

    private static async Task<DaemonProtocolException> ReadCallBodyErrorAsync(byte[] body)
    {
        using var stream = new MemoryStream(FrameBytes(DaemonFrameKind.Call, 1, body));
        return await CaptureAsync(async () =>
            await DaemonFrameCodec.ReadFrameAsync(
                stream, DaemonFrameKind.Call, DaemonProtocolJsonContext.Default.DaemonCall));
    }

    private static async Task<DaemonProtocolException> ReadBodyErrorAsync<TPayload>(
        DaemonFrameKind kind,
        uint correlationId,
        string body,
        JsonTypeInfo<TPayload> typeInfo)
        where TPayload : notnull
    {
        using var stream = new MemoryStream(
            FrameBytes(kind, correlationId, Encoding.UTF8.GetBytes(body)));
        return await CaptureAsync(async () =>
            await DaemonFrameCodec.ReadFrameAsync(stream, kind, typeInfo));
    }

    private static async Task<TPayload> ReadBodyAsync<TPayload>(
        DaemonFrameKind kind,
        uint correlationId,
        string body,
        JsonTypeInfo<TPayload> typeInfo)
        where TPayload : notnull
    {
        using var stream = new MemoryStream(
            FrameBytes(kind, correlationId, Encoding.UTF8.GetBytes(body)));
        var frame = await DaemonFrameCodec.ReadFrameAsync(stream, kind, typeInfo);
        frame.Should().NotBeNull();
        return frame!.Payload;
    }

    private static async Task<DaemonProtocolException> CaptureAsync(Func<Task> action)
    {
        var assertion = await action.Should().ThrowAsync<DaemonProtocolException>();
        return assertion.Which;
    }

    private static async Task<DaemonProtocolException> CaptureAsync<T>(Func<Task<T>> action)
    {
        Func<Task> wrapped = async () => { _ = await action(); };
        var assertion = await wrapped.Should().ThrowAsync<DaemonProtocolException>();
        return assertion.Which;
    }

    private static void AssertHeaderError(byte[] bytes, string code, string messagePart)
    {
        var assertion = () => DaemonFrameHeader.Decode(bytes);
        var exception = assertion.Should().Throw<DaemonProtocolException>().Which;
        exception.Code.Should().Be(code);
        exception.Message.Should().Contain(messagePart);
    }
}
