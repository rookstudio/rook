using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Sandbox.Guest;

/// <summary>Request/response DTOs for the <c>http.request</c> host operation. Bodies are base64 so
/// binary payloads cross the JSON transport unchanged.</summary>
internal sealed record GuestHttpHeader(string Name, IReadOnlyList<string> Values);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestHttpRequest(
    string Method,
    string Url,
    IReadOnlyList<GuestHttpHeader> Headers,
    string? BodyBase64 = null,
    bool Streaming = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestHttpResponse(
    int Status,
    IReadOnlyList<GuestHttpHeader> Headers,
    string? BodyBase64 = null,
    string? ContinuationId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestHttpChunk(
    string? BodyBase64,
    bool More);

/// <summary><see cref="HttpMessageHandler"/> that sends every request through the host transport
/// operation <c>http.request</c>. No ambient socket, proxy, cookie container or DNS lookup is
/// used; only absolute <c>http</c>/<c>https</c> URLs are accepted and every request and streamed
/// response is bounded. Large responses are pulled lazily chunk by chunk through <c>http.read</c>
/// and closed through <c>http.close</c>.</summary>
internal sealed class GuestHttpMessageHandler : HttpMessageHandler
{
    internal const int MaxRequestBodyBytes = 24 * 1024;

    /// <summary>Hard cumulative response-body cap for one proxied HTTP request (2 GiB).</summary>
    internal const long MaxResponseBodyBytes = 2L * 1024 * 1024 * 1024;

    internal const int MaxHeaders = 128;
    internal const int MaxHeaderNameBytes = 256;
    internal const int MaxHeaderValueBytes = 8 * 1024;
    internal const int MaxUrlBytes = 8 * 1024;
    internal const string Operation = "http.request";

    private readonly GuestHostCaller _caller;
    private readonly TimeSpan _timeout;
    private readonly int _maxRequestBodyBytes;
    private readonly long _maxResponseBodyBytes;

    public GuestHttpMessageHandler(
        GuestHostCaller caller,
        TimeSpan timeout,
        int maxRequestBodyBytes = MaxRequestBodyBytes,
        long maxResponseBodyBytes = MaxResponseBodyBytes)
    {
        _caller = caller ?? throw new ArgumentNullException(nameof(caller));
        if (timeout <= TimeSpan.Zero || timeout == Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        if (maxRequestBodyBytes <= 0 || maxRequestBodyBytes > MaxRequestBodyBytes)
            throw new ArgumentOutOfRangeException(nameof(maxRequestBodyBytes));
        if (maxResponseBodyBytes <= 0 || maxResponseBodyBytes > MaxResponseBodyBytes)
            throw new ArgumentOutOfRangeException(nameof(maxResponseBodyBytes));
        _timeout = timeout;
        _maxRequestBodyBytes = maxRequestBodyBytes;
        _maxResponseBodyBytes = maxResponseBodyBytes;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var uri = request.RequestUri;
        if (uri is null || !uri.IsAbsoluteUri)
            throw new HttpRequestException("Guest HTTP requests require an absolute URL.");
        if (uri.Scheme is not ("http" or "https"))
            throw new NotSupportedException("Guest HTTP requests allow only http and https URLs.");
        if (uri.OriginalString.Length == 0 || uri.OriginalString.Length > MaxUrlBytes)
            throw new HttpRequestException($"Guest HTTP URL exceeds {MaxUrlBytes} characters.");
        if (request.Method.Method.Length == 0 || request.Method.Method.Length > 32
            || GuestJson.HasControl(request.Method.Method))
        {
            throw new HttpRequestException("Guest HTTP method is invalid.");
        }

        var headers = new List<GuestHttpHeader>();
        AddHeaders(headers, request.Headers);
        if (request.Content is not null)
            AddHeaders(headers, request.Content.Headers);
        if (headers.Count > MaxHeaders)
            throw new HttpRequestException($"Guest HTTP request exceeds {MaxHeaders} headers.");

        string? bodyBase64 = null;
        if (request.Content is not null)
        {
            var body = await ReadContentBoundedAsync(
                request.Content, _maxRequestBodyBytes, cancellationToken).ConfigureAwait(false);
            bodyBase64 = Convert.ToBase64String(body);
        }

        var payload = new GuestHttpRequest(
            request.Method.Method.ToUpperInvariant(),
            uri.AbsoluteUri,
            headers,
            bodyBase64,
            Streaming: true);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);
        JsonElement? responseValue;
        try
        {
            responseValue = await _caller.CallAsync(
                Operation, null, payload, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (
            !cancellationToken.IsCancellationRequested
            && timeoutCts.IsCancellationRequested)
        {
            throw new TaskCanceledException(
                $"Guest HTTP request timed out after {_timeout.TotalSeconds:0.###} seconds.",
                exception,
                timeoutCts.Token);
        }
        catch (GuestHostCallException exception)
        {
            throw new HttpRequestException(
                $"Host refused the HTTP request ({exception.ErrorCode}): {exception.ErrorMessage}",
                exception);
        }

        if (responseValue is null)
            throw new HttpRequestException("The host returned no HTTP response.");

        GuestHttpResponse? response;
        try
        {
            response = JsonSerializer.Deserialize<GuestHttpResponse>(responseValue.Value, GuestJson.Options);
        }
        catch (JsonException exception)
        {
            throw new HttpRequestException("The host HTTP response is malformed.", exception);
        }

        if (response is null
            || response.Status is < 100 or > 599
            || response.Headers is null
            || response.Headers.Count > MaxHeaders)
        {
            throw new HttpRequestException("The host HTTP response status or headers are invalid.");
        }

        var continuationId = response.ContinuationId;
        var continuationActive = !string.IsNullOrEmpty(continuationId);
        ContinuationCloser? closer = null;
        HttpResponseMessage? message = null;
        try
        {
            byte[] bytes;
            if (string.IsNullOrEmpty(response.BodyBase64))
            {
                bytes = [];
            }
            else
            {
                bytes = DecodeBody(response.BodyBase64, _maxResponseBodyBytes);
            }

            HttpContent content;
            if (continuationActive)
            {
                if (continuationId is not { Length: > 0 and <= 128 }
                    || GuestJson.HasControl(continuationId))
                {
                    throw new HttpRequestException("The host HTTP continuation id is invalid.");
                }

                closer = new ContinuationCloser(_caller, continuationId);
                var stream = new GuestHttpContinuationStream(
                    _caller,
                    _timeout,
                    closer,
                    _maxResponseBodyBytes,
                    bytes);
                content = new StreamContent(stream);
            }
            else
            {
                content = new ByteArrayContent(bytes);
            }

            message = new HttpResponseMessage((HttpStatusCode)response.Status)
            {
                Content = content,
                RequestMessage = request,
                Version = request.Version,
            };
            foreach (var header in response.Headers)
            {
                ValidateHeader(header);
                if (string.Equals(header.Name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!message.Headers.TryAddWithoutValidation(header.Name, header.Values)
                    && !message.Content.Headers.TryAddWithoutValidation(header.Name, header.Values))
                {
                    throw new HttpRequestException($"Host HTTP response header '{header.Name}' is invalid.");
                }
            }

            if (continuationActive)
            {
                // The stream/content now owns closing the host continuation.
                continuationActive = false;
                closer = null;
            }

            var result = message;
            message = null;
            return result;
        }
        catch
        {
            message?.Dispose();
            throw;
        }
        finally
        {
            if (continuationActive && closer is not null)
                await closer.CloseAsync().ConfigureAwait(false);
        }
    }

    private sealed class ContinuationCloser
    {
        private readonly GuestHostCaller _caller;
        private readonly string _continuationId;
        private readonly object _gate = new();
        private Task? _closeTask;

        internal ContinuationCloser(GuestHostCaller caller, string continuationId)
        {
            _caller = caller;
            _continuationId = continuationId;
        }

        internal string ContinuationId => _continuationId;

        internal Task CloseAsync()
        {
            lock (_gate)
                return _closeTask ??= CloseCoreAsync();
        }

        internal void MarkCompleted()
        {
            lock (_gate)
                _closeTask ??= Task.CompletedTask;
        }

        private async Task CloseCoreAsync()
        {
            try
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _caller.CallDiscardAsync(
                        "http.close",
                        null,
                        new { continuationId = _continuationId },
                        closeCts.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
        }
    }

    private sealed class GuestHttpContinuationStream : Stream
    {
        private readonly GuestHostCaller _caller;
        private readonly TimeSpan _timeout;
        private readonly ContinuationCloser _closer;
        private readonly long _maxTotalBytes;
        private byte[] _pending;
        private int _pendingOffset;
        private long _receivedBytes;
        private bool _completed;
        private bool _disposed;

        internal GuestHttpContinuationStream(
            GuestHostCaller caller,
            TimeSpan timeout,
            ContinuationCloser closer,
            long maxTotalBytes,
            byte[] initialBytes)
        {
            _caller = caller;
            _timeout = timeout;
            _closer = closer;
            _maxTotalBytes = maxTotalBytes;
            _pending = initialBytes;
            _receivedBytes = initialBytes.Length;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override bool CanTimeout => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0)
                return 0;
            ObjectDisposedException.ThrowIf(_disposed, this);
            while (true)
            {
                if (_pendingOffset < _pending.Length)
                {
                    var count = Math.Min(buffer.Length, _pending.Length - _pendingOffset);
                    _pending.AsSpan(_pendingOffset, count).CopyTo(buffer.Span);
                    _pendingOffset += count;
                    if (_pendingOffset == _pending.Length)
                    {
                        _pending = [];
                        _pendingOffset = 0;
                    }

                    return count;
                }

                if (_completed)
                    return 0;
                var next = await FetchChunkAsync(cancellationToken).ConfigureAwait(false);
                if (next.Length == 0)
                    return 0;
                _pending = next;
                _pendingOffset = 0;
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        private async ValueTask<byte[]> FetchChunkAsync(CancellationToken ct)
        {
            _pending = [];
            _pendingOffset = 0;
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readCts.CancelAfter(_timeout);
            JsonElement? chunkValue;
            try
            {
                chunkValue = await _caller.CallAsync(
                        "http.read",
                        null,
                        new { continuationId = _closer.ContinuationId },
                        readCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException exception) when (
                !ct.IsCancellationRequested && readCts.IsCancellationRequested)
            {
                await _closer.CloseAsync().ConfigureAwait(false);
                throw new TaskCanceledException(
                    $"Guest HTTP response read timed out after {_timeout.TotalSeconds:0.###} seconds.",
                    exception,
                    readCts.Token);
            }
            catch (OperationCanceledException)
            {
                await _closer.CloseAsync().ConfigureAwait(false);
                throw;
            }
            catch (GuestHostCallException exception)
            {
                await _closer.CloseAsync().ConfigureAwait(false);
                throw new HttpRequestException(
                    $"Host refused the HTTP response chunk ({exception.ErrorCode}): {exception.ErrorMessage}",
                    exception);
            }
            catch
            {
                await _closer.CloseAsync().ConfigureAwait(false);
                throw;
            }

            if (chunkValue is null)
            {
                await _closer.CloseAsync().ConfigureAwait(false);
                throw new HttpRequestException("The host HTTP response chunk is missing.");
            }

            GuestHttpChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<GuestHttpChunk>(
                    chunkValue.Value,
                    GuestJson.Options);
            }
            catch (JsonException exception)
            {
                await _closer.CloseAsync().ConfigureAwait(false);
                throw new HttpRequestException("The host HTTP response chunk is malformed.", exception);
            }

            if (chunk is null)
            {
                await _closer.CloseAsync().ConfigureAwait(false);
                throw new HttpRequestException("The host HTTP response chunk is malformed.");
            }

            if (!chunk.More && string.IsNullOrEmpty(chunk.BodyBase64))
            {
                _completed = true;
                _closer.MarkCompleted();
                return [];
            }

            var remaining = _maxTotalBytes - _receivedBytes;
            if (remaining < 0)
            {
                await _closer.CloseAsync().ConfigureAwait(false);
                throw new HttpRequestException(
                    $"Guest HTTP response body exceeds {_maxTotalBytes} bytes.");
            }

            byte[] part;
            try
            {
                part = DecodeBody(chunk.BodyBase64, remaining);
            }
            catch
            {
                await _closer.CloseAsync().ConfigureAwait(false);
                throw;
            }

            if (chunk.More && part.Length == 0)
            {
                await _closer.CloseAsync().ConfigureAwait(false);
                throw new HttpRequestException("The host HTTP response chunk is malformed.");
            }

            _receivedBytes += part.Length;
            if (!chunk.More)
            {
                _completed = true;
                _closer.MarkCompleted();
            }

            return part;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                _pending = [];
                _pendingOffset = 0;
                _ = _closer.CloseAsync();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                _pending = [];
                _pendingOffset = 0;
                await _closer.CloseAsync().ConfigureAwait(false);
            }

            GC.SuppressFinalize(this);
            await base.DisposeAsync().ConfigureAwait(false);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private static byte[] DecodeBody(string? bodyBase64, long maxBytes)
    {
        if (string.IsNullOrEmpty(bodyBase64))
            return [];
        try
        {
            var maxEncoded = ((maxBytes + 2) / 3) * 4;
            if (bodyBase64.Length > maxEncoded)
                throw new HttpRequestException(
                    $"Guest HTTP response body exceeds {maxBytes} bytes.");
            var bytes = Convert.FromBase64String(bodyBase64);
            if (bytes.Length > maxBytes)
                throw new HttpRequestException(
                    $"Guest HTTP response body exceeds {maxBytes} bytes.");
            return bytes;
        }
        catch (FormatException exception)
        {
            throw new HttpRequestException("The host HTTP response body is not valid base64.", exception);
        }
    }

    private static async Task<byte[]> ReadContentBoundedAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken ct)
    {
        if (content.Headers.ContentLength is { } declared && declared > maxBytes)
        {
            throw new HttpRequestException(
                $"Guest HTTP request body exceeds {maxBytes} bytes.");
        }

        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            if (buffer.Length + read > maxBytes)
                throw new HttpRequestException($"Guest HTTP request body exceeds {maxBytes} bytes.");
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static void AddHeaders(
        List<GuestHttpHeader> target,
        HttpHeaders headers)
    {
        foreach (var header in headers)
        {
            if (target.Count >= MaxHeaders)
                throw new HttpRequestException($"Guest HTTP request exceeds {MaxHeaders} headers.");
            var values = header.Value.ToArray();
            if (string.IsNullOrEmpty(header.Key)
                || GuestJson.HasControl(header.Key)
                || !GuestJson.TryGetUtf8ByteCount(header.Key, out var nameBytes)
                || nameBytes > MaxHeaderNameBytes)
            {
                throw new HttpRequestException("Guest HTTP request contains an invalid header name.");
            }

            foreach (var value in values)
            {
                if (value is null
                    || GuestJson.HasControl(value)
                    || !GuestJson.TryGetUtf8ByteCount(value, out var valueBytes)
                    || valueBytes > MaxHeaderValueBytes)
                {
                    throw new HttpRequestException("Guest HTTP request contains an invalid header value.");
                }
            }

            target.Add(new GuestHttpHeader(header.Key, values));
        }
    }

    private static void ValidateHeader(GuestHttpHeader header)
    {
        if (header is null
            || string.IsNullOrEmpty(header.Name)
            || header.Values is null
            || GuestJson.HasControl(header.Name)
            || !GuestJson.TryGetUtf8ByteCount(header.Name, out var nameBytes)
            || nameBytes > MaxHeaderNameBytes)
        {
            throw new HttpRequestException("Host HTTP response contains an invalid header name.");
        }

        foreach (var value in header.Values)
        {
            if (value is null
                || value.Contains('\r', StringComparison.Ordinal)
                || value.Contains('\n', StringComparison.Ordinal)
                || !GuestJson.TryGetUtf8ByteCount(value, out var valueBytes)
                || valueBytes > MaxHeaderValueBytes)
            {
                throw new HttpRequestException($"Host HTTP response header '{header.Name}' has an invalid value.");
            }
        }
    }
}
