using System.Buffers.Binary;
using System.Text;
using Re.Host.Sandbox;

namespace Re.Host.Tests.Sandbox;

public sealed class SandboxChannelTests
{
    private static readonly string Digest = new('a', 64);
    private static readonly SandboxHandshake Handshake = new(
        "linux-x64-managed",
        1,
        Digest,
        "inv-1",
        "ses-1");

    [Fact]
    public async Task CodecRoundTripsEveryClosedFrameKindOneByteAtATime()
    {
        var frames = new[]
        {
            SandboxFrames.Hello(Handshake, sequence: 1),
            SandboxFrames.Ready(Handshake, sequence: 1),
            SandboxFrames.Invoke("inv-1", 1, "org.example/lookup@1", sequence: 2),
            SandboxFrames.Request("inv-1", 2, "rook/catalog.lookup@1", "res-1", "args", sequence: 3),
            SandboxFrames.Response("inv-1", 2, "value", sequence: 3),
            SandboxFrames.Cancel("inv-1", 2, "sandbox.cancelled", sequence: 4),
            SandboxFrames.Result("inv-1", 1, "done", sequence: 5),
            SandboxFrames.Failure("inv-1", 1, "flow.denied", "refused", sequence: 5),
            SandboxFrames.Cancelled("inv-1", 1, "sandbox.cancelled", sequence: 5),
        };

        using var stream = new MemoryStream();
        foreach (var frame in frames)
        {
            var write = await SandboxChannelCodec.WriteFrameAsync(
                stream,
                frame,
                SandboxChannelLimits.Default,
                CancellationToken.None);
            Assert.True(write.Succeeded, write.Error?.Code);
        }

        var chunked = new ChunkedReadStream(stream.ToArray(), maxChunk: 1);
        foreach (var expected in frames)
        {
            var read = await SandboxChannelCodec.ReadFrameAsync(
                chunked,
                SandboxChannelLimits.Default,
                CancellationToken.None);
            Assert.True(read.Succeeded, read.Error?.Code);
            Assert.Equal(expected, read.Frame);
        }

        var end = await SandboxChannelCodec.ReadFrameAsync(
            chunked,
            SandboxChannelLimits.Default,
            CancellationToken.None);
        Assert.False(end.Succeeded);
        Assert.True(end.IsEndOfStream);
        Assert.Null(end.Error);
    }

    [Fact]
    public async Task WriterValidatesBoundsAndClosedPayloadBeforeWriting()
    {
        using var output = new MemoryStream();

        var oversized = await SandboxChannelCodec.WriteFrameAsync(
            output,
            SandboxFrames.Hello(Handshake),
            new SandboxChannelLimits { MaxFrameBytes = 32 },
            CancellationToken.None);
        Assert.False(oversized.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolFrameTooLarge, oversized.Error!.Code);
        Assert.Equal(0, output.Length);

        var largeField = await SandboxChannelCodec.WriteFrameAsync(
            output,
            SandboxFrames.Request("inv-1", 1, "org.example/lookup@1", null, "args", 2),
            new SandboxChannelLimits { MaxFieldBytes = 4 },
            CancellationToken.None);
        Assert.False(largeField.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolFieldTooLarge, largeField.Error!.Code);
        Assert.Equal(0, output.Length);

        var largeString = await SandboxChannelCodec.WriteFrameAsync(
            output,
            SandboxFrames.Result("inv-1", 1, "abc", 2),
            new SandboxChannelLimits { MaxStringBytes = 2 },
            CancellationToken.None);
        Assert.False(largeString.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolStringTooLarge, largeString.Error!.Code);
        Assert.Equal(0, output.Length);

        var mismatched = await SandboxChannelCodec.WriteFrameAsync(
            output,
            new SandboxFrame(
                SandboxProtocol.Version,
                SandboxFrameKind.Invoke,
                1,
                "inv-1",
                1,
                new SandboxHelloPayload("linux-x64-managed", 1, Digest, "ses-1")),
            SandboxChannelLimits.Default,
            CancellationToken.None);
        Assert.False(mismatched.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, mismatched.Error!.Code);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task ReaderRejectsOversizedDeclaredLengthBeforeReadingPayload()
    {
        var limits = new SandboxChannelLimits { MaxFrameBytes = 32 };
        var oversized = await ReadRaw(Prefix(33), limits);
        Assert.False(oversized.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolFrameTooLarge, oversized.Error!.Code);

        var zero = await ReadRaw(Prefix(0), limits);
        Assert.False(zero.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, zero.Error!.Code);
    }

    [Fact]
    public async Task ReaderRejectsTruncatedPrefixAndPayload()
    {
        var shortPrefix = await ReadRaw(new byte[] { 0x00, 0x00 }, SandboxChannelLimits.Default);
        Assert.False(shortPrefix.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolTruncated, shortPrefix.Error!.Code);

        var noPayload = await ReadRaw(Prefix(5), SandboxChannelLimits.Default);
        Assert.False(noPayload.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolTruncated, noPayload.Error!.Code);

        var partialPayload = await ReadRaw([.. Prefix(5), 0x7B, 0x7D], SandboxChannelLimits.Default);
        Assert.False(partialPayload.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolTruncated, partialPayload.Error!.Code);

        var empty = await ReadRaw([], SandboxChannelLimits.Default);
        Assert.False(empty.Succeeded);
        Assert.True(empty.IsEndOfStream);
    }

    [Fact]
    public async Task ReaderRejectsInvalidUtf8Strictly()
    {
        var invalid = await ReadRaw(Framed(new byte[] { 0xFF, 0xFE }), SandboxChannelLimits.Default);
        Assert.False(invalid.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, invalid.Error!.Code);

        var prefix = Encoding.ASCII.GetBytes(
            "{\"version\":1,\"kind\":\"hello\",\"sequence\":1,\"invocationId\":\"inv-1\",\"payload\":{\"profileId\":\"");
        var suffix = Encoding.ASCII.GetBytes(
            "\",\"profileVersion\":1,\"descriptorDigest\":\"" + Digest
            + "\",\"sessionId\":\"ses-1\"}}");
        var payload = new byte[prefix.Length + 1 + suffix.Length];
        prefix.CopyTo(payload, 0);
        payload[prefix.Length] = 0xFF;
        suffix.CopyTo(payload, prefix.Length + 1);

        var invalidInsideString = await ReadRaw(Framed(payload), SandboxChannelLimits.Default);
        Assert.False(invalidInsideString.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, invalidInsideString.Error!.Code);
    }

    [Fact]
    public async Task ReaderRejectsUnknownMissingDuplicateAndTrailingFields()
    {
        var helloPayload = HandshakePayload(Handshake, extra: string.Empty);
        var valid = Envelope("hello", "1", "inv-1", helloPayload);

        var unknownEnvelope = await ReadRaw(
            Framed(Envelope("hello", "1", "inv-1", helloPayload, extraEnvelope: ",\"extra\":true")),
            SandboxChannelLimits.Default);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, unknownEnvelope.Error!.Code);

        var unknownPayload = await ReadRaw(
            Framed(Envelope("hello", "1", "inv-1", HandshakePayload(Handshake, ",\"extra\":true"))),
            SandboxChannelLimits.Default);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, unknownPayload.Error!.Code);

        var duplicate = await ReadRaw(
            Framed(Envelope("hello", "1,\"sequence\":1", "inv-1", helloPayload)),
            SandboxChannelLimits.Default);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, duplicate.Error!.Code);

        var missingEnvelope = await ReadRaw(
            Framed("{\"version\":1,\"kind\":\"hello\",\"invocationId\":\"inv-1\",\"payload\":"
                + helloPayload + "}"),
            SandboxChannelLimits.Default);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, missingEnvelope.Error!.Code);

        var missingPayload = await ReadRaw(
            Framed(Envelope(
                "hello",
                "1",
                "inv-1",
                "{\"profileId\":\"linux-x64-managed\",\"profileVersion\":1,\"descriptorDigest\":\""
                + Digest + "\"}")),
            SandboxChannelLimits.Default);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, missingPayload.Error!.Code);

        var trailing = await ReadRaw(
            Framed(valid + " {\"version\":1}"),
            SandboxChannelLimits.Default);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, trailing.Error!.Code);
    }

    [Fact]
    public async Task ReaderEnforcesStringCollectionDepthAndFieldLimits()
    {
        var resultPayload = "{\"value\":\"abc\"}";
        var largeString = await ReadRaw(
            Framed(Envelope("result", "1", "inv-1", resultPayload, callIdJson: ",\"callId\":1")),
            new SandboxChannelLimits { MaxStringBytes = 2 });
        Assert.False(largeString.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolStringTooLarge, largeString.Error!.Code);

        var largeField = await ReadRaw(
            Framed(Envelope("hello", "1", "inv-1", HandshakePayload(Handshake))),
            new SandboxChannelLimits { MaxFieldBytes = 4 });
        Assert.False(largeField.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolFieldTooLarge, largeField.Error!.Code);

        var collection = await ReadRaw(
            Framed(Envelope(
                "hello",
                "1",
                "inv-1",
                HandshakePayload(Handshake, ",\"items\":[1,2,3]"))),
            new SandboxChannelLimits { MaxCollectionItems = 2 });
        Assert.False(collection.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolCollectionTooLarge, collection.Error!.Code);

        var depth = await ReadRaw(
            Framed(Envelope(
                "hello",
                "1",
                "inv-1",
                HandshakePayload(Handshake, ",\"a\":{\"b\":{\"c\":1}}"))),
            new SandboxChannelLimits { MaxDepth = 3 });
        Assert.False(depth.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolDepth, depth.Error!.Code);
    }

    [Fact]
    public async Task ReceiverRejectsHandshakeMismatchInBothDirections()
    {
        var mismatchedHello = Handshake with { DescriptorDigest = new string('b', 64) };
        var guestStream = new MemoryStream();
        await Write(guestStream, SandboxFrames.Hello(mismatchedHello));
        guestStream.Position = 0;
        var guest = new SandboxChannelReceiver(
            guestStream,
            SandboxChannelRole.Guest,
            Handshake);
        var guestRead = await guest.ReadFrameAsync(CancellationToken.None);
        Assert.False(guestRead.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolHandshake, guestRead.Error!.Code);

        var mismatchedReady = Handshake with { SessionId = "ses-2" };
        var hostStream = new MemoryStream();
        await Write(hostStream, SandboxFrames.Ready(mismatchedReady));
        hostStream.Position = 0;
        var host = new SandboxChannelReceiver(
            hostStream,
            SandboxChannelRole.Host,
            Handshake);
        var hostRead = await host.ReadFrameAsync(CancellationToken.None);
        Assert.False(hostRead.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolHandshake, hostRead.Error!.Code);
    }

    [Fact]
    public async Task ReceiverAcceptsHandshakeThenInvokeThenCancel()
    {
        var stream = new MemoryStream();
        await Write(stream, SandboxFrames.Hello(Handshake, 1));
        await Write(stream, SandboxFrames.Invoke("inv-1", 1, "org.example/work@1", 2));
        await Write(stream, SandboxFrames.Cancel("inv-1", 1, "sandbox.cancelled", 3));
        stream.Position = 0;
        var guest = new SandboxChannelReceiver(
            stream,
            SandboxChannelRole.Guest,
            Handshake);

        var hello = await guest.ReadFrameAsync(CancellationToken.None);
        Assert.True(hello.Succeeded, hello.Error?.Code);
        Assert.Equal(SandboxFrameKind.Hello, hello.Frame!.Kind);

        var invoke = await guest.ReadFrameAsync(CancellationToken.None);
        Assert.True(invoke.Succeeded, invoke.Error?.Code);
        Assert.Equal(SandboxFrameKind.Invoke, invoke.Frame!.Kind);

        var cancel = await guest.ReadFrameAsync(CancellationToken.None);
        Assert.True(cancel.Succeeded, cancel.Error?.Code);
        Assert.Equal(SandboxFrameKind.Cancel, cancel.Frame!.Kind);
    }

    [Fact]
    public async Task ReceiverRejectsOutOfOrderSequenceAndNonMonotonicCallIds()
    {
        var sequenceStream = new MemoryStream();
        await Write(sequenceStream, SandboxFrames.Ready(Handshake, 1));
        await Write(sequenceStream, SandboxFrames.Request("inv-1", 1, "op", null, "a", 3));
        sequenceStream.Position = 0;
        var sequenceReceiver = new SandboxChannelReceiver(
            sequenceStream,
            SandboxChannelRole.Host,
            Handshake);
        var ready = await sequenceReceiver.ReadFrameAsync(CancellationToken.None);
        Assert.True(ready.Succeeded, ready.Error?.Code);
        var outOfOrder = await sequenceReceiver.ReadFrameAsync(CancellationToken.None);
        Assert.False(outOfOrder.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolSequence, outOfOrder.Error!.Code);

        var callStream = new MemoryStream();
        await Write(callStream, SandboxFrames.Ready(Handshake, 1));
        await Write(callStream, SandboxFrames.Request("inv-1", 5, "op", null, "a", 2));
        await Write(callStream, SandboxFrames.Request("inv-1", 5, "op", null, "b", 3));
        callStream.Position = 0;
        var callReceiver = new SandboxChannelReceiver(
            callStream,
            SandboxChannelRole.Host,
            Handshake);
        Assert.True((await callReceiver.ReadFrameAsync(CancellationToken.None)).Succeeded);
        Assert.True((await callReceiver.ReadFrameAsync(CancellationToken.None)).Succeeded);
        var nonMonotonic = await callReceiver.ReadFrameAsync(CancellationToken.None);
        Assert.False(nonMonotonic.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolSequence, nonMonotonic.Error!.Code);
    }

    [Fact]
    public async Task ReceiverRejectsDuplicateTerminalAndPostTerminalFrames()
    {
        var duplicateStream = new MemoryStream();
        await Write(duplicateStream, SandboxFrames.Ready(Handshake, 1));
        await Write(duplicateStream, SandboxFrames.Result("inv-1", 1, "first", 2));
        await Write(duplicateStream, SandboxFrames.Failure("inv-1", 1, "flow.denied", "second", 3));
        duplicateStream.Position = 0;
        var duplicateReceiver = new SandboxChannelReceiver(
            duplicateStream,
            SandboxChannelRole.Host,
            Handshake);
        Assert.True((await duplicateReceiver.ReadFrameAsync(CancellationToken.None)).Succeeded);
        var terminal = await duplicateReceiver.ReadFrameAsync(CancellationToken.None);
        Assert.True(terminal.Succeeded, terminal.Error?.Code);
        var duplicate = await duplicateReceiver.ReadFrameAsync(CancellationToken.None);
        Assert.False(duplicate.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolTerminal, duplicate.Error!.Code);

        var trailingStream = new MemoryStream();
        await Write(trailingStream, SandboxFrames.Ready(Handshake, 1));
        await Write(trailingStream, SandboxFrames.Cancelled("inv-1", 1, "sandbox.cancelled", 2));
        await Write(trailingStream, SandboxFrames.Request("inv-1", 2, "op", null, "late", 3));
        trailingStream.Position = 0;
        var trailingReceiver = new SandboxChannelReceiver(
            trailingStream,
            SandboxChannelRole.Host,
            Handshake);
        Assert.True((await trailingReceiver.ReadFrameAsync(CancellationToken.None)).Succeeded);
        var cancelled = await trailingReceiver.ReadFrameAsync(CancellationToken.None);
        Assert.True(cancelled.Succeeded, cancelled.Error?.Code);
        var trailing = await trailingReceiver.ReadFrameAsync(CancellationToken.None);
        Assert.False(trailing.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ProtocolTerminal, trailing.Error!.Code);
    }

    private static async Task Write(Stream stream, SandboxFrame frame)
    {
        var result = await SandboxChannelCodec.WriteFrameAsync(
            stream,
            frame,
            SandboxChannelLimits.Default,
            CancellationToken.None);
        Assert.True(result.Succeeded, result.Error?.Code);
    }

    private static async Task<SandboxFrameReadResult> ReadRaw(
        byte[] bytes,
        SandboxChannelLimits limits)
    {
        using var stream = new MemoryStream(bytes);
        return await SandboxChannelCodec.ReadFrameAsync(stream, limits, CancellationToken.None);
    }

    private static string Envelope(
        string kind,
        string sequenceJson,
        string invocationId,
        string payload,
        string extraEnvelope = "",
        string callIdJson = "") =>
        "{\"version\":1,\"kind\":\"" + kind + "\",\"sequence\":" + sequenceJson
        + ",\"invocationId\":\"" + invocationId + "\"" + callIdJson + extraEnvelope
        + ",\"payload\":" + payload + "}";

    private static string HandshakePayload(SandboxHandshake handshake, string extra = "") =>
        "{\"profileId\":\"" + handshake.ProfileId + "\",\"profileVersion\":" + handshake.ProfileVersion
        + ",\"descriptorDigest\":\"" + handshake.DescriptorDigest + "\",\"sessionId\":\""
        + handshake.SessionId + "\"" + extra + "}";

    private static byte[] Prefix(uint length)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, length);
        return bytes;
    }

    private static byte[] Framed(string json) => Framed(Encoding.UTF8.GetBytes(json));

    private static byte[] Framed(byte[] payload)
    {
        var framed = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(framed, (uint)payload.Length);
        payload.CopyTo(framed, 4);
        return framed;
    }

    private sealed class ChunkedReadStream(byte[] data, int maxChunk) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;

        public override long Position
        {
            get => _offset;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var take = Math.Min(Math.Min(maxChunk, count), data.Length - _offset);
            if (take <= 0)
                return 0;
            Array.Copy(data, _offset, buffer, offset, take);
            _offset += take;
            return take;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var take = Math.Min(Math.Min(maxChunk, buffer.Length), data.Length - _offset);
            if (take <= 0)
                return ValueTask.FromResult(0);
            data.AsSpan(_offset, take).CopyTo(buffer.Span);
            _offset += take;
            return ValueTask.FromResult(take);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
