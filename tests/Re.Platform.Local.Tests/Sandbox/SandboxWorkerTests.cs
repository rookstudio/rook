using System.Text.Json;
using System.Threading.Channels;
using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class SandboxWorkerTests
{
    private static readonly SandboxHandshake Handshake = new(
        "linux-x64-managed",
        1,
        new string('a', 64),
        "inv-1",
        "ses-1");

    [Fact]
    public void NoExecSeccompFilterDeniesExecveAndExecveatAndAllowsRuntimeCalls()
    {
        var program = SandboxNoExecSeccomp.BuildProgram();
        Assert.Equal(
            SandboxNoExecSeccomp.RetKillProcess,
            SandboxNoExecSeccomp.Evaluate(program, SandboxNoExecSeccomp.AuditArchX8664 ^ 1, 0));
        Assert.Equal(
            SandboxNoExecSeccomp.RetErrnoEperm,
            SandboxNoExecSeccomp.Evaluate(program, SandboxNoExecSeccomp.AuditArchX8664, 59));
        Assert.Equal(
            SandboxNoExecSeccomp.RetErrnoEperm,
            SandboxNoExecSeccomp.Evaluate(program, SandboxNoExecSeccomp.AuditArchX8664, 322));
        foreach (var nr in new uint[] { 0, 1, 3, 9, 10, 56, 157, 228, 231, 317 })
        {
            Assert.Equal(
                SandboxNoExecSeccomp.RetAllow,
                SandboxNoExecSeccomp.Evaluate(program, SandboxNoExecSeccomp.AuditArchX8664, nr));
        }
    }

    [Fact]
    public void ClosedOperationFixtureHandlesEchoComputeAndMetadataAndRejectsEverythingElse()
    {
        Assert.True(SandboxWorkerOperations.TryParse(
            "worker.echo@1:68656c6c6f",
            out var echo,
            out _,
            out _));
        var echoResult = JsonDocument.Parse(
            SandboxWorkerOperations.Execute(echo!, CancellationToken.None).Value).RootElement;
        Assert.Equal("worker.echo@1", echoResult.GetProperty("operation").GetString());
        Assert.Equal("hello", echoResult.GetProperty("value").GetString());
        Assert.Equal(5, echoResult.GetProperty("metadata").GetProperty("inputBytes").GetInt32());

        Assert.True(SandboxWorkerOperations.TryParse(
            "worker.compute@1:6162",
            out var compute,
            out _,
            out _));
        var computeResult = JsonDocument.Parse(
            SandboxWorkerOperations.Execute(compute!, CancellationToken.None).Value).RootElement;
        Assert.Equal("worker.compute@1", computeResult.GetProperty("operation").GetString());
        Assert.Equal("fnv1a64", computeResult.GetProperty("metadata").GetProperty("algorithm").GetString());
        Assert.Equal("089c4407b545986a", computeResult.GetProperty("value").GetString());

        Assert.True(SandboxWorkerOperations.TryParse(
            "worker.metadata@1",
            out var metadata,
            out _,
            out _));
        var metadataResult = JsonDocument.Parse(
            SandboxWorkerOperations.Execute(metadata!, CancellationToken.None).Value).RootElement;
        Assert.Equal("ready", metadataResult.GetProperty("value").GetString());
        Assert.Equal(
            3,
            metadataResult.GetProperty("metadata").GetProperty("operations").GetArrayLength());

        foreach (var invalid in new[]
                 {
                     "",
                     "worker.unknown@1",
                     "worker.metadata@1:00",
                     "worker.echo@1",
                     "worker.echo@1:0",
                     "worker.echo@1:GG",
                     "worker.compute@1:" + new string('0', (SandboxWorkerOperations.MaximumInputBytes + 1) * 2),
                 })
        {
            Assert.False(SandboxWorkerOperations.TryParse(
                invalid,
                out _,
                out var code,
                out _));
            Assert.Equal("request.invalid", code);
        }
    }

    [Fact]
    public async Task WorkerSessionRoundTripsStrictFramesForEchoOperation()
    {
        var inputFrames = await EncodeAsync(
            SandboxFrames.Hello(Handshake, 1),
            SandboxFrames.Invoke(Handshake.InvocationId, 1, "worker.echo@1:6869", 2));
        using var input = new PrefixThenBlockStream(inputFrames);
        using var output = new MemoryStream();
        try
        {
            var exit = await SandboxWorkerSession.RunAsync(
                input,
                output,
                noExecInstaller: () => SandboxNoExecFilterResult.Success);

            Assert.Equal(0, exit);
            var frames = await DecodeAsync(output.ToArray());
            Assert.Equal(2, frames.Count);
            Assert.Equal(SandboxFrameKind.Ready, frames[0].Kind);
            Assert.Equal(1, frames[0].Sequence);
            Assert.Equal(SandboxFrameKind.Result, frames[1].Kind);
            Assert.Equal(2, frames[1].Sequence);
            var value = Assert.IsType<SandboxResultPayload>(frames[1].Payload).Value;
            using var json = JsonDocument.Parse(value);
            Assert.Equal("hi", json.RootElement.GetProperty("value").GetString());
        }
        finally
        {
            input.Release();
        }
    }

    [Fact]
    public async Task WorkerSessionFailsClosedWhenSeccompOrOperationIsUnavailable()
    {
        var seccompInput = await EncodeAsync(
            SandboxFrames.Hello(Handshake, 1),
            SandboxFrames.Invoke(Handshake.InvocationId, 1, "worker.metadata@1", 2));
        using (var input = new PrefixThenBlockStream(seccompInput))
        using (var output = new MemoryStream())
        {
            try
            {
                var exit = await SandboxWorkerSession.RunAsync(
                    input,
                    output,
                    noExecInstaller: () => SandboxNoExecFilterResult.Failed("seccomp test refusal"));
                Assert.Equal(0, exit);
                var frames = await DecodeAsync(output.ToArray());
                Assert.Equal(SandboxFrameKind.Failure, frames[1].Kind);
                var failure = Assert.IsType<SandboxFailurePayload>(frames[1].Payload);
                Assert.Equal("sandbox.unavailable", failure.Code);
                Assert.Contains("seccomp test refusal", failure.Message);
            }
            finally
            {
                input.Release();
            }
        }

        var invalidInput = await EncodeAsync(
            SandboxFrames.Hello(Handshake, 1),
            SandboxFrames.Invoke(Handshake.InvocationId, 1, "worker.unknown@1", 2));
        using (var input = new PrefixThenBlockStream(invalidInput))
        using (var output = new MemoryStream())
        {
            try
            {
                var exit = await SandboxWorkerSession.RunAsync(
                    input,
                    output,
                    noExecInstaller: () => SandboxNoExecFilterResult.Success);
                Assert.Equal(0, exit);
                var frames = await DecodeAsync(output.ToArray());
                Assert.Equal(SandboxFrameKind.Failure, frames[1].Kind);
                var failure = Assert.IsType<SandboxFailurePayload>(frames[1].Payload);
                Assert.Equal("request.invalid", failure.Code);
            }
            finally
            {
                input.Release();
            }
        }
    }

    [Fact]
    public async Task WorkerSessionExitsOnEofAndCancellationWithoutHanging()
    {
        using (var empty = new MemoryStream())
        using (var output = new MemoryStream())
        {
            Assert.Equal(2, await SandboxWorkerSession.RunAsync(empty, output));
            Assert.Equal(0L, output.Length);
        }

        using var blocking = new PrefixThenBlockStream([]);
        using var cancelOutput = new MemoryStream();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var exit = await SandboxWorkerSession.RunAsync(
            blocking,
            cancelOutput,
            cts.Token,
            noExecInstaller: () => SandboxNoExecFilterResult.Success);
        Assert.Equal(2, exit);
        Assert.Equal(0L, cancelOutput.Length);
    }

    [Fact]
    public void WorkerProjectHasNoProductStoreOrModuleReferences()
    {
        var root = FindRepoRoot();
        var project = File.ReadAllText(
            Path.Combine(root, "src", "Re.Sandbox.Worker", "Re.Sandbox.Worker.csproj"));
        Assert.DoesNotContain("<ProjectReference", project, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<PackageReference", project, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Re.Product", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Re.Modules", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Re.Module.", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Re.Application", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Re.Host\\Re.Host.csproj", project, StringComparison.Ordinal);
    }

    [Fact]
    public void HostCallCodecRoundTripsStrictEnvelopesAndRejectsMalformedOnes()
    {
        var success = SandboxHostCallCodec.Encode(SandboxHostCallReply.Success("value"));
        Assert.True(success.Succeeded, success.Error?.Detail);
        Assert.Equal("{\"ok\":true,\"value\":\"value\"}", success.Envelope);
        var decodedSuccess = SandboxHostCallCodec.Decode(success.Envelope);
        Assert.True(decodedSuccess.Succeeded, decodedSuccess.Error?.Detail);
        Assert.Equal(SandboxHostCallReply.Success("value"), decodedSuccess.Reply);

        var bareSuccess = SandboxHostCallCodec.Encode(SandboxHostCallReply.Success());
        Assert.True(bareSuccess.Succeeded, bareSuccess.Error?.Detail);
        Assert.Equal("{\"ok\":true}", bareSuccess.Envelope);
        Assert.True(SandboxHostCallCodec.Decode(bareSuccess.Envelope).Succeeded);

        var failure = SandboxHostCallCodec.Encode(
            SandboxHostCallReply.Failure("host.denied", "not allowed"));
        Assert.True(failure.Succeeded, failure.Error?.Detail);
        Assert.Equal(
            "{\"ok\":false,\"code\":\"host.denied\",\"message\":\"not allowed\"}",
            failure.Envelope);
        var decodedFailure = SandboxHostCallCodec.Decode(failure.Envelope);
        Assert.True(decodedFailure.Succeeded, decodedFailure.Error?.Detail);
        Assert.Equal(
            SandboxHostCallReply.Failure("host.denied", "not allowed"),
            decodedFailure.Reply);

        Assert.False(SandboxHostCallCodec.Encode(
            new SandboxHostCallReply(true, Code: "host.invalid")).Succeeded);
        Assert.False(SandboxHostCallCodec.Encode(
            new SandboxHostCallReply(true, Message: "unexpected")).Succeeded);
        Assert.False(SandboxHostCallCodec.Encode(
            new SandboxHostCallReply(false)).Succeeded);
        Assert.False(SandboxHostCallCodec.Encode(
            new SandboxHostCallReply(false, Value: "v", Code: "host.invalid")).Succeeded);
        Assert.False(SandboxHostCallCodec.Encode(
            new SandboxHostCallReply(false, Code: "bad code")).Succeeded);
        Assert.False(SandboxHostCallCodec.Encode(
            new SandboxHostCallReply(
                true,
                Value: new string('x', SandboxChannelLimits.Default.MaxStringBytes))).Succeeded);
        Assert.False(SandboxHostCallCodec.Encode(null).Succeeded);

        foreach (var invalid in new[]
                 {
                     null,
                     string.Empty,
                     "not-json",
                     "[]",
                     "\"ok\"",
                     "{\"ok\":true,\"ok\":true}",
                     "{\"ok\":true,\"unknown\":1}",
                     "{\"ok\":true,\"value\":1}",
                     "{\"ok\":true,\"value\":null}",
                     "{\"ok\":true,\"code\":\"host.invalid\"}",
                     "{\"ok\":true,\"message\":\"unexpected\"}",
                     "{\"ok\":false}",
                     "{\"ok\":false,\"code\":\"\"}",
                     "{\"ok\":false,\"code\":\"c\",\"code\":\"d\"}",
                     "{\"ok\":false,\"code\":\"c\",\"value\":\"v\"}",
                     "{\"ok\":false,\"message\":\"m\"}",
                     "{\"ok\":\"true\"}",
                     "{\"ok\":true} trailing",
                 })
        {
            var result = SandboxHostCallCodec.Decode(invalid);
            Assert.False(result.Succeeded, invalid ?? "<null>");
            Assert.Null(result.Reply);
            Assert.NotNull(result.Error);
        }
    }

    [Fact]
    public async Task WorkerGuestRoundTripsMultipleHostCallsWithStrictSequences()
    {
        var hostToGuest = new ChannelPipe();
        var guestToHost = new ChannelPipe();
        var hostCalls = new List<SandboxHostCall>();
        Func<string, ISandboxHostCallClient, CancellationToken, ValueTask<string>> handler =
            async (operation, client, ct) =>
            {
                var first = await client.CallAsync("host.alpha", "res-1", "arg-1", ct);
                var second = await client.CallAsync("host.beta", null, "arg-2", ct);
                var third = await client.CallAsync("host.gamma", "res-3", "arg-3", ct);
                return $"{operation}:{first.Value}|{second.Code}:{second.Message}|{third.Value}";
            };

        var sessionTask = SandboxWorkerSession.RunGuestAsync(
            hostToGuest.Reader,
            guestToHost.Writer,
            handler,
            noExecInstaller: () => SandboxNoExecFilterResult.Success);
        var hostTask = DriveHostAsync(
            hostToGuest.Writer,
            guestToHost.Reader,
            Handshake,
            "guest.run@1",
            (call, callId) =>
            {
                hostCalls.Add(call);
                return callId switch
                {
                    1 => new HostResponse(Reply: SandboxHostCallReply.Success("one")),
                    2 => new HostResponse(Reply: SandboxHostCallReply.Failure("host.denied", "no")),
                    _ => new HostResponse(Reply: SandboxHostCallReply.Success("three")),
                };
            });

        var exit = await sessionTask.WaitAsync(TimeSpan.FromSeconds(5));
        var exchange = await hostTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, exit);
        Assert.Equal(3, hostCalls.Count);
        Assert.Equal(new SandboxHostCall("host.alpha", "res-1", "arg-1"), hostCalls[0]);
        Assert.Equal(new SandboxHostCall("host.beta", null, "arg-2"), hostCalls[1]);
        Assert.Equal(new SandboxHostCall("host.gamma", "res-3", "arg-3"), hostCalls[2]);

        Assert.Equal(
            new[]
            {
                SandboxFrameKind.Ready,
                SandboxFrameKind.Request,
                SandboxFrameKind.Request,
                SandboxFrameKind.Request,
                SandboxFrameKind.Result,
            },
            exchange.GuestFrames.Select(frame => frame.Kind).ToArray());
        Assert.Equal(
            new long[] { 1, 2, 3, 4, 5 },
            exchange.GuestFrames.Select(frame => frame.Sequence).ToArray());
        Assert.Equal(
            new long[] { 1, 2, 3 },
            exchange.GuestFrames
                .Where(frame => frame.Kind == SandboxFrameKind.Request)
                .Select(frame => frame.CallId!.Value)
                .ToArray());
        Assert.Equal(
            new long[] { 3, 4, 5 },
            exchange.HostResponses.Select(frame => frame.Sequence).ToArray());
        Assert.Equal(
            new long[] { 1, 2, 3 },
            exchange.HostResponses.Select(frame => frame.CallId!.Value).ToArray());
        var result = Assert.IsType<SandboxResultPayload>(exchange.GuestFrames[^1].Payload);
        Assert.Equal("guest.run@1:one|host.denied:no|three", result.Value);
    }

    [Fact]
    public async Task WorkerGuestTerminalDoesNotWaitForBlockedPipeCancellation()
    {
        var hostToGuest = new ChannelPipe(ignoreReadCancellation: true);
        var guestToHost = new ChannelPipe();
        Func<string, ISandboxHostCallClient, CancellationToken, ValueTask<string>> handler =
            async (operation, client, ct) =>
            {
                var reply = await client.CallAsync("host.once", null, "{}", ct);
                return $"{operation}:{reply.Value}";
            };
        try
        {
            var sessionTask = SandboxWorkerSession.RunGuestAsync(
                hostToGuest.Reader,
                guestToHost.Writer,
                handler,
                noExecInstaller: () => SandboxNoExecFilterResult.Success);
            var hostTask = DriveHostAsync(
                hostToGuest.Writer,
                guestToHost.Reader,
                Handshake,
                "guest.blocked@1",
                (_, _) => new HostResponse(Reply: SandboxHostCallReply.Success("ok")));

            var exit = await sessionTask.WaitAsync(TimeSpan.FromSeconds(5));
            var exchange = await hostTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, exit);
            Assert.Equal(
                new[]
                {
                    SandboxFrameKind.Ready,
                    SandboxFrameKind.Request,
                    SandboxFrameKind.Result,
                },
                exchange.GuestFrames.Select(frame => frame.Kind).ToArray());
            var result = Assert.IsType<SandboxResultPayload>(exchange.GuestFrames[^1].Payload);
            Assert.Equal("guest.blocked@1:ok", result.Value);
        }
        finally
        {
            hostToGuest.Writer.Dispose();
        }
    }

    [Fact]
    public async Task WorkerGuestHostCancelCancelsPendingCallAndTerminal()
    {
        var hostToGuest = new ChannelPipe();
        var guestToHost = new ChannelPipe();
        Func<string, ISandboxHostCallClient, CancellationToken, ValueTask<string>> handler =
            async (operation, client, ct) =>
            {
                try
                {
                    var reply = await client.CallAsync("host.wait", null, "payload", ct);
                    return reply.Succeeded ? "unexpected-success" : "unexpected-failure";
                }
                catch (OperationCanceledException)
                {
                    return "handler-observed-cancel";
                }
            };

        var sessionTask = SandboxWorkerSession.RunGuestAsync(
            hostToGuest.Reader,
            guestToHost.Writer,
            handler,
            noExecInstaller: () => SandboxNoExecFilterResult.Success);
        var hostTask = DriveHostAsync(
            hostToGuest.Writer,
            guestToHost.Reader,
            Handshake,
            "guest.wait@1",
            (_, _) => new HostResponse(CancelCode: "host.cancel"));

        var exit = await sessionTask.WaitAsync(TimeSpan.FromSeconds(5));
        var exchange = await hostTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, exit);
        Assert.Equal(
            new[] { SandboxFrameKind.Ready, SandboxFrameKind.Request, SandboxFrameKind.Cancelled },
            exchange.GuestFrames.Select(frame => frame.Kind).ToArray());
        Assert.Equal(
            new long[] { 1, 2, 3 },
            exchange.GuestFrames.Select(frame => frame.Sequence).ToArray());
        var cancelled = Assert.IsType<SandboxCancelledPayload>(exchange.GuestFrames[^1].Payload);
        Assert.Equal("host.cancel", cancelled.Code);
    }

    [Fact]
    public async Task WorkerGuestFailsClosedOnMalformedHostReplyEnvelope()
    {
        var hostToGuest = new ChannelPipe();
        var guestToHost = new ChannelPipe();
        Func<string, ISandboxHostCallClient, CancellationToken, ValueTask<string>> handler =
            async (operation, client, ct) =>
            {
                var reply = await client.CallAsync("host.broken", null, "payload", ct);
                return reply.Succeeded ? "unexpected" : reply.Code ?? "missing";
            };

        var sessionTask = SandboxWorkerSession.RunGuestAsync(
            hostToGuest.Reader,
            guestToHost.Writer,
            handler,
            noExecInstaller: () => SandboxNoExecFilterResult.Success);
        var hostTask = DriveHostAsync(
            hostToGuest.Writer,
            guestToHost.Reader,
            Handshake,
            "guest.broken@1",
            (_, _) => new HostResponse(RawValue: "not-json"));

        var exit = await sessionTask.WaitAsync(TimeSpan.FromSeconds(5));
        var exchange = await hostTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, exit);
        Assert.Equal(
            new[] { SandboxFrameKind.Ready, SandboxFrameKind.Request, SandboxFrameKind.Failure },
            exchange.GuestFrames.Select(frame => frame.Kind).ToArray());
        var failure = Assert.IsType<SandboxFailurePayload>(exchange.GuestFrames[^1].Payload);
        Assert.Equal(SandboxRefusalCodes.ProtocolInvalid, failure.Code);
    }

    private static async Task<HostDriverResult> DriveHostAsync(
        Stream hostOutput,
        Stream hostInput,
        SandboxHandshake handshake,
        string operation,
        Func<SandboxHostCall, long, HostResponse> respond)
    {
        await WriteFrameAsync(hostOutput, SandboxFrames.Hello(handshake, 1));
        var ready = await ReadFrameAsync(hostInput);
        Assert.True(ready.Succeeded, ready.Error?.Detail);
        Assert.Equal(SandboxFrameKind.Ready, ready.Frame!.Kind);
        Assert.Equal(1, ready.Frame.Sequence);

        await WriteFrameAsync(
            hostOutput,
            SandboxFrames.Invoke(handshake.InvocationId, 1, operation, 2));
        var guestFrames = new List<SandboxFrame> { ready.Frame };
        var hostResponses = new List<SandboxFrame>();
        long hostSequence = 3;
        long lastCallId = 0;
        while (true)
        {
            var read = await ReadFrameAsync(hostInput);
            Assert.True(read.Succeeded, read.Error?.Detail ?? "unexpected end of stream");
            var frame = read.Frame!;
            guestFrames.Add(frame);
            if (frame.Kind == SandboxFrameKind.Request)
            {
                var payload = Assert.IsType<SandboxRequestPayload>(frame.Payload);
                var callId = frame.CallId!.Value;
                Assert.True(callId > lastCallId, "request call ids must be strictly increasing");
                lastCallId = callId;
                var call = new SandboxHostCall(
                    payload.Operation,
                    payload.ResourceId,
                    payload.Arguments);
                var response = respond(call, callId);
                if (response.CancelCode is not null)
                {
                    var cancel = SandboxFrames.Cancel(
                        handshake.InvocationId,
                        callId,
                        response.CancelCode,
                        hostSequence++);
                    hostResponses.Add(cancel);
                    await WriteFrameAsync(hostOutput, cancel);
                }
                else
                {
                    var envelope = response.RawValue ?? Encode(
                        response.Reply ?? SandboxHostCallReply.Failure("host.invalid"));
                    var reply = SandboxFrames.Response(
                        handshake.InvocationId,
                        callId,
                        envelope,
                        hostSequence++);
                    hostResponses.Add(reply);
                    await WriteFrameAsync(hostOutput, reply);
                }

                continue;
            }

            if (SandboxFrameKinds.IsTerminal(frame.Kind))
                break;
            Assert.True(false, $"unexpected guest frame kind {frame.Kind}");
        }

        return new HostDriverResult(guestFrames, hostResponses);
    }

    private static string Encode(SandboxHostCallReply reply)
    {
        var encoded = SandboxHostCallCodec.Encode(reply);
        Assert.True(encoded.Succeeded, encoded.Error?.Detail);
        return encoded.Envelope!;
    }

    private static async Task WriteFrameAsync(Stream stream, SandboxFrame frame)
    {
        var result = await SandboxChannelCodec.WriteFrameAsync(
            stream,
            frame,
            SandboxChannelLimits.Default,
            CancellationToken.None);
        Assert.True(result.Succeeded, result.Error?.Detail);
    }

    private static async Task<SandboxFrameReadResult> ReadFrameAsync(Stream stream) =>
        await SandboxChannelCodec.ReadFrameAsync(
            stream,
            SandboxChannelLimits.Default,
            CancellationToken.None);

    private sealed record HostResponse(
        SandboxHostCallReply? Reply = null,
        string? RawValue = null,
        string? CancelCode = null);

    private sealed record HostDriverResult(
        List<SandboxFrame> GuestFrames,
        List<SandboxFrame> HostResponses);

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "rook.slnx")))
                return current.FullName;
            current = current.Parent;
        }

        throw new InvalidOperationException("repository root was not found");
    }

    private static async Task<byte[]> EncodeAsync(params SandboxFrame[] frames)
    {
        using var stream = new MemoryStream();
        foreach (var frame in frames)
        {
            var result = await SandboxChannelCodec.WriteFrameAsync(
                stream,
                frame,
                SandboxChannelLimits.Default,
                CancellationToken.None);
            Assert.True(result.Succeeded, result.Error?.Code);
        }

        return stream.ToArray();
    }

    private static async Task<List<SandboxFrame>> DecodeAsync(byte[] data)
    {
        using var stream = new MemoryStream(data);
        var frames = new List<SandboxFrame>();
        while (true)
        {
            var read = await SandboxChannelCodec.ReadFrameAsync(
                stream,
                SandboxChannelLimits.Default,
                CancellationToken.None);
            if (read.IsEndOfStream)
                return frames;
            Assert.True(read.Succeeded, read.Error?.Code);
            frames.Add(read.Frame!);
        }
    }

    private sealed class ChannelPipe(bool ignoreReadCancellation = false)
    {
        private readonly Channel<byte[]> _channel = Channel.CreateUnbounded<byte[]>();
        private Stream? _reader;
        private Stream? _writer;
        private byte[]? _current;
        private int _offset;
        private bool _writerCompleted;

        internal Stream Reader => _reader ??= new Endpoint(this, read: true);
        internal Stream Writer => _writer ??= new Endpoint(this, read: false);

        private async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct)
        {
            var copy = buffer.ToArray();
            await _channel.Writer.WriteAsync(copy, ct).ConfigureAwait(false);
        }

        private void CompleteWriter() => _channel.Writer.TryComplete();

        private async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken ct)
        {
            while (true)
            {
                if (_current is not null)
                {
                    if (_offset < _current.Length)
                    {
                        var take = Math.Min(destination.Length, _current.Length - _offset);
                        _current.AsSpan(_offset, take).CopyTo(destination.Span);
                        _offset += take;
                        return take;
                    }

                    _current = null;
                    _offset = 0;
                }

                if (_writerCompleted)
                    return 0;
                if (!await _channel.Reader
                    .WaitToReadAsync(ignoreReadCancellation ? CancellationToken.None : ct)
                    .ConfigureAwait(false))
                {
                    _writerCompleted = true;
                    return 0;
                }

                if (_channel.Reader.TryRead(out var next))
                {
                    _current = next;
                    _offset = 0;
                }
            }
        }

        private sealed class Endpoint(ChannelPipe pipe, bool read) : Stream
        {
            public override bool CanRead => read;
            public override bool CanSeek => false;
            public override bool CanWrite => !read;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count) =>
                ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();

            public override ValueTask<int> ReadAsync(
                Memory<byte> buffer,
                CancellationToken cancellationToken = default) =>
                read
                    ? pipe.ReadAsync(buffer, cancellationToken)
                    : throw new NotSupportedException();

            public override Task<int> ReadAsync(
                byte[] buffer,
                int offset,
                int count,
                CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override void Write(byte[] buffer, int offset, int count) =>
                WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();

            public override ValueTask WriteAsync(
                ReadOnlyMemory<byte> buffer,
                CancellationToken cancellationToken = default)
            {
                if (read)
                    throw new NotSupportedException();
                return pipe.WriteAsync(buffer, cancellationToken);
            }

            public override Task WriteAsync(
                byte[] buffer,
                int offset,
                int count,
                CancellationToken cancellationToken) =>
                WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override long Seek(long offset, SeekOrigin origin) =>
                throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing && !read)
                    pipe.CompleteWriter();
                base.Dispose(disposing);
            }
        }
    }

    private sealed class PrefixThenBlockStream(byte[] prefix) : Stream
    {
        private readonly byte[] _prefix = prefix;
        private readonly TaskCompletionSource _released =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _offset;

        internal void Release() => _released.TrySetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_offset < _prefix.Length)
            {
                var take = Math.Min(buffer.Length, _prefix.Length - _offset);
                _prefix.AsSpan(_offset, take).CopyTo(buffer.Span);
                _offset += take;
                return take;
            }

            await _released.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
