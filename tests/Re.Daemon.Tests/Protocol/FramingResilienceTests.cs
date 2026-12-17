using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Application;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Protocol;

public sealed class FramingResilienceTests
{
    [Fact]
    public async Task Random_frame_mutations_only_produce_valid_frames_or_typed_protocol_refusals()
    {
        var frames = await BuildValidFramesAsync();
        var random = new DeterministicRandom(0x5EEDC0DE_1234ABCDUL);
        for (var iteration = 0; iteration < 400; iteration++)
        {
            var source = frames[random.Next(frames.Length)];
            await ReadAndExpectTypedOutcomeAsync(Mutate(source, random));
        }

        for (var iteration = 0; iteration < 200; iteration++)
        {
            var payloadLength = random.Next(4) == 0 ? random.Next(200) : random.Next(32);
            var bytes = new byte[DaemonFrameHeader.Size + payloadLength];
            Encoding.ASCII.GetBytes(
                random.Next(2) == 0 ? "RKD1" : "XXXX",
                bytes.AsSpan(0, 4));
            bytes[4] = (byte)random.Next(3);
            bytes[5] = (byte)random.Next(12);
            bytes[6] = (byte)random.Next(2);
            bytes[7] = (byte)random.Next(2);
            BinaryPrimitives.WriteUInt32LittleEndian(
                bytes.AsSpan(8, 4), (uint)random.Next(int.MaxValue));
            BinaryPrimitives.WriteUInt32LittleEndian(
                bytes.AsSpan(12, 4), (uint)payloadLength);
            random.NextBytes(bytes.AsSpan(DaemonFrameHeader.Size));
            await ReadAndExpectTypedOutcomeAsync(bytes);
        }
    }

    [Fact]
    public async Task Event_control_and_reply_writers_enforce_exact_boundaries_before_writing()
    {
        var eventTemplate = new OperationStreamEvent(
            new OperationLogEvent("op-1", 1, ProtocolTestData.At, "info", ""));
        var eventBase = JsonSerializer.SerializeToUtf8Bytes(
            eventTemplate, DaemonProtocolJsonContext.Default.DaemonStreamEvent).Length;
        var nearEvent = new OperationStreamEvent(
            new OperationLogEvent(
                "op-1",
                1,
                ProtocolTestData.At,
                "info",
                new string('e', DaemonLimits.MaxFrameBytes - eventBase)));
        JsonSerializer.SerializeToUtf8Bytes(
                nearEvent, DaemonProtocolJsonContext.Default.DaemonStreamEvent)
            .Length.Should().Be(DaemonLimits.MaxFrameBytes);
        await AssertWritesAtLimitAsync(
            DaemonFrameKind.Event, 2, nearEvent, DaemonLimits.MaxFrameBytes);
        var overEvent = new OperationStreamEvent(
            new OperationLogEvent(
                "op-1",
                1,
                ProtocolTestData.At,
                "info",
                new string('e', DaemonLimits.MaxFrameBytes - eventBase + 1)));
        await AssertWriteTooLargeAsync(
            DaemonFrameKind.Event, 2, overEvent, DaemonLimits.MaxFrameBytes);

        var errorTemplate = new ApiError(DaemonErrorCodes.Overloaded, "");
        var errorBase = JsonSerializer.SerializeToUtf8Bytes(
            errorTemplate, DaemonProtocolJsonContext.Default.ApiError).Length;
        var nearError = new ApiError(
            DaemonErrorCodes.Overloaded,
            new string('x', DaemonLimits.MaxControlFrameBytes - errorBase));
        JsonSerializer.SerializeToUtf8Bytes(
                nearError, DaemonProtocolJsonContext.Default.ApiError)
            .Length.Should().Be(DaemonLimits.MaxControlFrameBytes);
        await AssertWritesAtLimitAsync(
            DaemonFrameKind.Error, 0, nearError, DaemonLimits.MaxControlFrameBytes);
        var overError = new ApiError(
            DaemonErrorCodes.Overloaded,
            new string('x', DaemonLimits.MaxControlFrameBytes - errorBase + 1));
        await AssertWriteTooLargeAsync(
            DaemonFrameKind.Error, 0, overError, DaemonLimits.MaxControlFrameBytes);

        var reloadTemplate = new ReloadReply("catalog-1", "", "permissive", "4", []);
        var reloadBase = JsonSerializer.SerializeToUtf8Bytes(
            reloadTemplate, DaemonProtocolJsonContext.Default.DaemonReply).Length;
        var nearReload = reloadTemplate with
        {
            CatalogDigest = new string('d', DaemonLimits.MaxControlFrameBytes - reloadBase),
        };
        JsonSerializer.SerializeToUtf8Bytes(
                nearReload, DaemonProtocolJsonContext.Default.DaemonReply)
            .Length.Should().Be(DaemonLimits.MaxControlFrameBytes);
        await AssertWritesAtLimitAsync(
            DaemonFrameKind.Reply, 5, nearReload, DaemonLimits.MaxControlFrameBytes);
        var overReload = reloadTemplate with
        {
            CatalogDigest = new string('d', DaemonLimits.MaxControlFrameBytes - reloadBase + 1),
        };
        await AssertWriteTooLargeAsync(
            DaemonFrameKind.Reply, 5, overReload, DaemonLimits.MaxControlFrameBytes);

        var packageTemplate = new ContentPackage("pkg:mod", "Mod", "mod", Summary: "");
        var pageTemplate = new Page<ContentPackage>(
            [packageTemplate], null, "catalog-1", 17, "epoch-1");
        var searchTemplate = new ContentSearchPageReply(pageTemplate);
        var searchBase = JsonSerializer.SerializeToUtf8Bytes(
            searchTemplate, DaemonProtocolJsonContext.Default.DaemonReply).Length;
        var nearSearch = new ContentSearchPageReply(
            new Page<ContentPackage>(
                [packageTemplate with
                {
                    Summary = new string('s', DaemonLimits.MaxCallFrameBytes - searchBase),
                }],
                null,
                "catalog-1",
                17,
                "epoch-1"));
        JsonSerializer.SerializeToUtf8Bytes(
                nearSearch, DaemonProtocolJsonContext.Default.DaemonReply)
            .Length.Should().Be(DaemonLimits.MaxCallFrameBytes);
        await AssertWritesAtLimitAsync(
            DaemonFrameKind.Reply, 5, nearSearch, DaemonLimits.MaxCallFrameBytes);
        var overSearch = new ContentSearchPageReply(
            new Page<ContentPackage>(
                [packageTemplate with
                {
                    Summary = new string('s', DaemonLimits.MaxCallFrameBytes - searchBase + 1),
                }],
                null,
                "catalog-1",
                17,
                "epoch-1"));
        await AssertWriteTooLargeAsync(
            DaemonFrameKind.Reply, 5, overSearch, DaemonLimits.MaxCallFrameBytes);

        var oversizedSearchBody = JsonSerializer.SerializeToUtf8Bytes(
            new ContentSearchPageReply(
                new Page<ContentPackage>(
                    [packageTemplate with
                    {
                        Summary = new string('s', DaemonLimits.MaxCallFrameBytes - searchBase + 128),
                    }],
                    null,
                    "catalog-1",
                    17,
                    "epoch-1")),
            DaemonProtocolJsonContext.Default.DaemonReply);
        oversizedSearchBody.Length.Should().BeGreaterThan(DaemonLimits.MaxCallFrameBytes)
            .And.BeLessThanOrEqualTo(DaemonLimits.MaxOperationOutcomeReplyBytes);
        using (var stream = new MemoryStream(
                   RawFrame(DaemonFrameKind.Reply, 5, oversizedSearchBody)))
        {
            var error = await CaptureAsync(async () =>
                await DaemonFrameCodec.ReadFrameAsync(
                    stream, DaemonFrameKind.Reply, DaemonProtocolJsonContext.Default.DaemonReply));
            error.Code.Should().Be(DaemonErrorCodes.FrameTooLarge);
            error.Error.Details!["limit"].Should().Be(
                DaemonLimits.MaxCallFrameBytes.ToString(CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public async Task Outcome_reply_carries_a_near_bound_terminal_result_and_refuses_an_over_bound_envelope()
    {
        var contract = OperationResultContracts.For(typeof(string));
        var outcomeTemplate = new OperationOutcomeReply(
            true,
            "op-1",
            OperationStatus.Succeeded,
            contract,
            new StringValue(""),
            null,
            []);
        var outcomeBase = JsonSerializer.SerializeToUtf8Bytes(
            outcomeTemplate, DaemonProtocolJsonContext.Default.DaemonReply).Length;

        // A canonical JSON string result of exactly MaxTerminalResultBytes: quotes plus payload.
        var nearOutcome = outcomeTemplate with
        {
            Value = new StringValue(new string('r', DaemonLimits.MaxTerminalResultBytes - 2)),
        };
        var nearBody = JsonSerializer.SerializeToUtf8Bytes(
            nearOutcome, DaemonProtocolJsonContext.Default.DaemonReply);
        nearBody.Length.Should().BeGreaterThan(DaemonLimits.MaxCallFrameBytes,
            "the outcome envelope pushes a Product-bound result past the ordinary reply budget");
        nearBody.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxOperationOutcomeReplyBytes);
        using (var stream = new MemoryStream())
        {
            await DaemonFrameCodec.WriteFrameAsync(stream, DaemonFrameKind.Reply, 9, nearOutcome);
            stream.Length.Should().Be(DaemonFrameHeader.Size + nearBody.Length);
            stream.Position = 0;
            var frame = await DaemonFrameCodec.ReadFrameAsync(
                stream, DaemonFrameKind.Reply, DaemonProtocolJsonContext.Default.DaemonReply);
            var decoded = frame!.Payload.Should().BeOfType<OperationOutcomeReply>().Which;
            decoded.Value.Should().BeOfType<StringValue>().Which.Value
                .Should().HaveLength(DaemonLimits.MaxTerminalResultBytes - 2);
        }

        var overOutcome = outcomeTemplate with
        {
            Value = new StringValue(
                new string('r', DaemonLimits.MaxOperationOutcomeReplyBytes + 1 - outcomeBase)),
        };
        await AssertWriteTooLargeAsync(
            DaemonFrameKind.Reply,
            9,
            overOutcome,
            DaemonLimits.MaxOperationOutcomeReplyBytes);
    }

    private static async Task<byte[][]> BuildValidFramesAsync()
    {
        (DaemonFrameKind Kind, uint Correlation, object Payload)[] payloads =
        [
            (DaemonFrameKind.Hello, 0, ProtocolTestData.HelloRequest()),
            (DaemonFrameKind.Call, 7, new GetSettingCall("theme")),
            (DaemonFrameKind.Reply, 7, new StreamOpenedReply(3)),
            (
                DaemonFrameKind.Event,
                3,
                new OperationStreamEvent(
                    new OperationLogEvent("op-1", 1, ProtocolTestData.At, "info", "line"))
            ),
            (DaemonFrameKind.StreamControl, 3, new StreamEnd()),
            (DaemonFrameKind.Error, 0, new ApiError(DaemonErrorCodes.Overloaded, "busy")),
            (DaemonFrameKind.Ping, 0, new PingCall(42)),
            (DaemonFrameKind.Pong, 0, new PongReply(42)),
        ];
        var frames = new byte[payloads.Length][];
        for (var index = 0; index < payloads.Length; index++)
        {
            using var stream = new MemoryStream();
            await DaemonFrameCodec.WriteFrameAsync(
                stream,
                payloads[index].Kind,
                payloads[index].Correlation,
                payloads[index].Payload);
            frames[index] = stream.ToArray();
        }
        return frames;
    }

    private static byte[] Mutate(byte[] source, DeterministicRandom random)
    {
        var mutated = source.ToArray();
        var operations = 1 + random.Next(3);
        for (var operation = 0; operation < operations; operation++)
        {
            switch (random.Next(5))
            {
                case 0 when mutated.Length > 0:
                    Array.Resize(ref mutated, random.Next(mutated.Length));
                    break;
                case 1 when mutated.Length > 0:
                    mutated[random.Next(mutated.Length)] ^= (byte)(1 + random.Next(255));
                    break;
                case 2:
                {
                    var extra = new byte[1 + random.Next(8)];
                    random.NextBytes(extra);
                    var offset = mutated.Length;
                    Array.Resize(ref mutated, mutated.Length + extra.Length);
                    extra.CopyTo(mutated, offset);
                    break;
                }
                case 3 when mutated.Length > 0:
                    mutated[random.Next(mutated.Length)] = (byte)random.Next(256);
                    break;
                case 4 when mutated.Length > 0:
                {
                    var index = random.Next(mutated.Length);
                    mutated[index] = (byte)'"';
                    break;
                }
                default:
                    break;
            }
        }
        return mutated;
    }

    private static async Task ReadAndExpectTypedOutcomeAsync(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var header = await DaemonFrameCodec.ReadHeaderAsync(stream);
            if (header is null)
                return;
            await ReadBodyForKindAsync(stream, header.Value);
        }
        catch (DaemonProtocolException error)
        {
            error.Code.Should().NotBeNullOrEmpty();
            error.Error.Message.Should().NotBeNullOrEmpty();
        }
    }

    private static async Task ReadBodyForKindAsync(Stream stream, DaemonFrameHeader header)
    {
        switch (header.Kind)
        {
            case DaemonFrameKind.Hello:
                await DaemonFrameCodec.ReadBodyAsync(
                    stream, header, DaemonProtocolJsonContext.Default.HelloRequest);
                break;
            case DaemonFrameKind.Call:
                await DaemonFrameCodec.ReadBodyAsync(
                    stream, header, DaemonProtocolJsonContext.Default.DaemonCall);
                break;
            case DaemonFrameKind.Reply:
                await DaemonFrameCodec.ReadBodyAsync(
                    stream, header, DaemonProtocolJsonContext.Default.DaemonReply);
                break;
            case DaemonFrameKind.Event:
                await DaemonFrameCodec.ReadBodyAsync(
                    stream, header, DaemonProtocolJsonContext.Default.DaemonStreamEvent);
                break;
            case DaemonFrameKind.StreamControl:
                await DaemonFrameCodec.ReadBodyAsync(
                    stream, header, DaemonProtocolJsonContext.Default.DaemonStreamControl);
                break;
            case DaemonFrameKind.Error:
                await DaemonFrameCodec.ReadBodyAsync(
                    stream, header, DaemonProtocolJsonContext.Default.ApiError);
                break;
            case DaemonFrameKind.Ping:
                await DaemonFrameCodec.ReadBodyAsync(
                    stream, header, DaemonProtocolJsonContext.Default.PingCall);
                break;
            case DaemonFrameKind.Pong:
                await DaemonFrameCodec.ReadBodyAsync(
                    stream, header, DaemonProtocolJsonContext.Default.PongReply);
                break;
        }
    }

    private static byte[] RawFrame(
        DaemonFrameKind kind,
        uint correlationId,
        ReadOnlySpan<byte> body)
    {
        var frame = new byte[DaemonFrameHeader.Size + body.Length];
        "RKD1"u8.CopyTo(frame);
        frame[4] = (byte)DaemonWire.WireVersion;
        frame[5] = (byte)kind;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8, 4), correlationId);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(12, 4), body.Length);
        body.CopyTo(frame.AsSpan(DaemonFrameHeader.Size));
        return frame;
    }

    private static async Task AssertWritesAtLimitAsync(
        DaemonFrameKind kind,
        uint correlationId,
        object payload,
        int expectedBodyLength)
    {
        using var stream = new MemoryStream();
        await DaemonFrameCodec.WriteFrameAsync(stream, kind, correlationId, payload);
        stream.Length.Should().Be(DaemonFrameHeader.Size + expectedBodyLength);
        var header = DaemonFrameHeader.Decode(
            stream.GetBuffer().AsSpan(0, DaemonFrameHeader.Size));
        header.Kind.Should().Be(kind);
        header.CorrelationId.Should().Be(correlationId);
        header.PayloadLength.Should().Be(expectedBodyLength);
    }

    private static async Task AssertWriteTooLargeAsync(
        DaemonFrameKind kind,
        uint correlationId,
        object payload,
        int expectedLimit)
    {
        using var stream = new MemoryStream();
        var error = await CaptureAsync(async () =>
            await DaemonFrameCodec.WriteFrameAsync(stream, kind, correlationId, payload));
        error.Code.Should().Be(DaemonErrorCodes.FrameTooLarge);
        error.Error.Details!["limit"].Should().Be(
            expectedLimit.ToString(CultureInfo.InvariantCulture));
        stream.Length.Should().Be(
            0, "oversized frames are refused before any header bytes are written");
    }

    private static async Task<DaemonProtocolException> CaptureAsync(Func<Task> action)
    {
        var assertion = await action.Should().ThrowAsync<DaemonProtocolException>();
        return assertion.Which;
    }

    private sealed class DeterministicRandom
    {
        private ulong _state;

        public DeterministicRandom(ulong seed) => _state = seed == 0 ? 1 : seed;

        public uint Next()
        {
            _state ^= _state << 13;
            _state ^= _state >> 7;
            _state ^= _state << 17;
            return (uint)(_state >> 16);
        }

        public int Next(int maxExclusive) =>
            maxExclusive <= 0 ? 0 : (int)(Next() % (uint)maxExclusive);

        public void NextBytes(Span<byte> buffer)
        {
            for (var index = 0; index < buffer.Length; index++)
                buffer[index] = (byte)Next();
        }
    }
}
