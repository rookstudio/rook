using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestHttpStreamingTests
{
    private const int ChunkBytes = 16 * 1024;
    private static readonly Type HandlerType = typeof(GuestModuleRuntime).Assembly
        .GetType("Re.Sandbox.Guest.GuestHttpMessageHandler", throwOnError: true)!;
    private static readonly Type CallerType = typeof(GuestModuleRuntime).Assembly
        .GetType("Re.Sandbox.Guest.GuestHostCaller", throwOnError: true)!;

    [Fact]
    public async Task GetByteArrayAndStreamReadBodyLargerThanFourMiBInChunks()
    {
        var payload = new byte[4 * 1024 * 1024 + 137];
        for (var index = 0; index < payload.Length; index++)
            payload[index] = (byte)((index * 13 + 5) % 251);
        var expectedHash = SHA256.HashData(payload);

        var bufferTransport = new StreamingHostTransport(payload);
        using var bufferClient = new HttpClient(
            CreateHandler(bufferTransport),
            disposeHandler: true);
        var body = await bufferClient.GetByteArrayAsync("https://example.test/large.bin");
        body.Length.Should().Be(payload.Length);
        SHA256.HashData(body).Should().Equal(expectedHash);
        bufferTransport.StreamingFlagSeen.Should().BeTrue();
        bufferTransport.ReadCalls.Should().BeGreaterThan(250);

        var streamTransport = new StreamingHostTransport(payload);
        using var streamClient = new HttpClient(
            CreateHandler(streamTransport),
            disposeHandler: true);
        using var response = await streamClient.GetAsync(
            "https://example.test/large.bin",
            HttpCompletionOption.ResponseHeadersRead);
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, CancellationToken.None);
            if (read == 0)
                break;
            total += read;
            hash.AppendData(buffer, 0, read);
        }

        total.Should().Be(payload.Length);
        hash.GetHashAndReset().Should().Equal(expectedHash);
        streamTransport.ReadCalls.Should().BeGreaterThan(250);
    }

    [Fact]
    public async Task TinyResponseUsesInlineBodyWithoutContinuationCalls()
    {
        var payload = Encoding.UTF8.GetBytes("tiny response");
        var transport = new StreamingHostTransport(payload);
        using var client = new HttpClient(CreateHandler(transport), disposeHandler: true);

        var body = await client.GetStringAsync("https://example.test/tiny");

        body.Should().Be("tiny response");
        transport.StreamingFlagSeen.Should().BeTrue();
        transport.ReadCalls.Should().Be(0);
        transport.CloseCalls.Should().Be(0);
    }

    [Fact]
    public async Task DisposingResponseAndCancellingReadInvokeClose()
    {
        var payload = new byte[64 * 1024];
        var disposeTransport = new StreamingHostTransport(payload);
        using var disposeClient = new HttpClient(
            CreateHandler(disposeTransport),
            disposeHandler: true);
        var response = await disposeClient.GetAsync(
            "https://example.test/dispose",
            HttpCompletionOption.ResponseHeadersRead);
        disposeTransport.ReadCalls.Should().Be(0);
        response.Dispose();
        disposeTransport.CloseCalls.Should().Be(1);

        var cancelTransport = new StreamingHostTransport(
            payload,
            blockReads: true);
        using var cancelClient = new HttpClient(
            CreateHandler(cancelTransport),
            disposeHandler: true);
        using var cancelResponse = await cancelClient.GetAsync(
            "https://example.test/cancel",
            HttpCompletionOption.ResponseHeadersRead);
        await using var cancelStream = await cancelResponse.Content.ReadAsStreamAsync();
        var readBuffer = new byte[64 * 1024];
        (await cancelStream.ReadAsync(readBuffer, CancellationToken.None))
            .Should().Be(ChunkBytes);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await FluentActions.Awaiting(async () =>
                await cancelStream.ReadAsync(readBuffer, cancellation.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        cancelTransport.CloseCalls.Should().Be(1);
    }

    [Fact]
    public async Task ReadTimeoutClosesAndGuestCumulativeCapStopsStreaming()
    {
        var declaredPayload = new byte[64 * 1024];
        var timeoutTransport = new StreamingHostTransport(
            declaredPayload,
            delayReads: TimeSpan.FromMilliseconds(500));
        using var timeoutClient = new HttpClient(
            CreateHandler(timeoutTransport, timeout: TimeSpan.FromMilliseconds(100)),
            disposeHandler: true);
        using var timeoutResponse = await timeoutClient.GetAsync(
            "https://example.test/slow-read",
            HttpCompletionOption.ResponseHeadersRead);
        await using var timeoutStream = await timeoutResponse.Content.ReadAsStreamAsync();
        var timeoutBuffer = new byte[64 * 1024];
        var initialRead = await timeoutStream.ReadAsync(timeoutBuffer, CancellationToken.None);
        initialRead.Should().Be(ChunkBytes);
        await FluentActions.Awaiting(async () =>
            {
                var read = await timeoutStream.ReadAsync(timeoutBuffer, CancellationToken.None);
                read.Should().BeGreaterThan(0);
            })
            .Should().ThrowAsync<OperationCanceledException>();
        timeoutTransport.CloseCalls.Should().Be(1);

        var payload = new byte[60_000];
        for (var index = 0; index < payload.Length; index++)
            payload[index] = (byte)(index % 251);
        var capTransport = new StreamingHostTransport(payload);
        using var capClient = new HttpClient(
            CreateHandler(capTransport, maxResponseBytes: 40_000),
            disposeHandler: true);
        using var capResponse = await capClient.GetAsync(
            "https://example.test/capped",
            HttpCompletionOption.ResponseHeadersRead);
        await using var capStream = await capResponse.Content.ReadAsStreamAsync();
        var capBuffer = new byte[64 * 1024];
        await FluentActions.Awaiting(async () =>
        {
            while (await capStream.ReadAsync(capBuffer, CancellationToken.None) != 0)
            {
            }
        }).Should().ThrowAsync<HttpRequestException>();
        capTransport.CloseCalls.Should().Be(1);
    }

    [Fact]
    public async Task PerChunkTimeoutDoesNotCancelHealthyLongStream()
    {
        var payload = new byte[4 * ChunkBytes];
        for (var index = 0; index < payload.Length; index++)
            payload[index] = (byte)(index % 251);
        var transport = new StreamingHostTransport(
            payload,
            delayPerCall: TimeSpan.FromMilliseconds(120));
        using var client = new HttpClient(
            CreateHandler(transport, timeout: TimeSpan.FromMilliseconds(300)),
            disposeHandler: true);

        var body = await client.GetByteArrayAsync("https://example.test/healthy.bin");

        body.Length.Should().Be(payload.Length);
        SHA256.HashData(body).Should().Equal(SHA256.HashData(payload));
        transport.ReadCalls.Should().BeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public async Task RuntimeRejectsOutOfRangeStreamingResponseCaps()
    {
        using var temp = new TempRoot();
        var transport = new FakeHostTransport();
        var config = TestSupport.Config(temp);

        await FluentActions.Awaiting(() => GuestModuleRuntime.StartAsync(
                config.ToJson(),
                transport,
                new GuestModuleRuntimeOptions { HttpMaxResponseBodyBytes = 0 }))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => GuestModuleRuntime.StartAsync(
                config.ToJson(),
                transport,
                new GuestModuleRuntimeOptions
                {
                    HttpMaxResponseBodyBytes = GuestModuleRuntimeOptions.MaximumHttpResponseBodyBytes + 1,
                }))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    private static HttpMessageHandler CreateHandler(
        IGuestHostTransport transport,
        TimeSpan? timeout = null,
        long? maxResponseBytes = null)
    {
        var caller = Activator.CreateInstance(
            CallerType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: new object[] { transport },
            culture: null)!;
        return (HttpMessageHandler)Activator.CreateInstance(
            HandlerType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: new object[]
            {
                caller,
                timeout ?? TimeSpan.FromSeconds(30),
                24 * 1024,
                maxResponseBytes ?? GuestModuleRuntimeOptions.MaximumHttpResponseBodyBytes,
            },
            culture: null)!;
    }

    private sealed class StreamingHostTransport : IGuestHostTransport
    {
        private readonly byte[] _payload;
        private readonly TimeSpan _delayPerCall;
        private readonly TimeSpan _delayReads;
        private readonly bool _blockReads;
        private readonly object _gate = new();
        private int _offset;
        private string? _continuationId;
        private int _readCalls;
        private int _closeCalls;
        private bool _streamingFlagSeen;

        public StreamingHostTransport(
            byte[] payload,
            TimeSpan? delayPerCall = null,
            TimeSpan? delayReads = null,
            bool blockReads = false)
        {
            _payload = payload;
            _delayPerCall = delayPerCall ?? TimeSpan.Zero;
            _delayReads = delayReads ?? TimeSpan.Zero;
            _blockReads = blockReads;
        }

        public bool StreamingFlagSeen
        {
            get
            {
                lock (_gate)
                    return _streamingFlagSeen;
            }
        }

        public int ReadCalls
        {
            get
            {
                lock (_gate)
                    return _readCalls;
            }
        }

        public int CloseCalls
        {
            get
            {
                lock (_gate)
                    return _closeCalls;
            }
        }

        public async ValueTask<string> CallAsync(
            string operation,
            string? resourceId,
            string arguments,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (_delayPerCall > TimeSpan.Zero)
                await Task.Delay(_delayPerCall, ct).ConfigureAwait(false);
            if (operation == "http.read" && _delayReads > TimeSpan.Zero)
                await Task.Delay(_delayReads, ct).ConfigureAwait(false);
            if (operation == "http.read" && _blockReads)
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            lock (_gate)
            {
                switch (operation)
                {
                    case "http.request":
                    {
                        using var document = JsonDocument.Parse(arguments);
                        _streamingFlagSeen = document.RootElement.TryGetProperty(
                            "streaming", out var streaming) && streaming.GetBoolean();
                        var firstLength = Math.Min(ChunkBytes, _payload.Length);
                        var firstChunk = firstLength == 0
                            ? Array.Empty<byte>()
                            : _payload.AsSpan(0, firstLength).ToArray();
                        _offset = firstLength;
                        _continuationId = _offset < _payload.Length ? "stream-1" : null;
                        return Reply(new
                        {
                            status = 200,
                            headers = Array.Empty<object>(),
                            bodyBase64 = firstChunk.Length == 0
                                ? null
                                : Convert.ToBase64String(firstChunk),
                            continuationId = _continuationId,
                        });
                    }

                    case "http.read":
                    {
                        _readCalls++;
                        using var document = JsonDocument.Parse(arguments);
                        var requested = document.RootElement
                            .GetProperty("continuationId")
                            .GetString();
                        if (_continuationId is null
                            || !string.Equals(requested, _continuationId, StringComparison.Ordinal))
                        {
                            return Failure("host.http-stream-not-found");
                        }

                        var remaining = _payload.Length - _offset;
                        var take = Math.Min(ChunkBytes, remaining);
                        var chunk = _payload.AsSpan(_offset, take).ToArray();
                        _offset += take;
                        var more = _offset < _payload.Length;
                        if (!more)
                            _continuationId = null;
                        return Reply(new
                        {
                            bodyBase64 = Convert.ToBase64String(chunk),
                            more,
                        });
                    }

                    case "http.close":
                    {
                        _closeCalls++;
                        _continuationId = null;
                        return Reply(null);
                    }

                    default:
                        throw new InvalidOperationException(
                            $"Unexpected host operation '{operation}'.");
                }
            }
        }

        private static string Reply(object? value) =>
            GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                true,
                value is null
                    ? null
                    : JsonSerializer.SerializeToElement(value, TestSupport.Json)));

        private static string Failure(string code) =>
            GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                false,
                null,
                code,
                "The continuation does not exist."));
    }
}
