using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using FluentAssertions;

namespace Re.GameKit.Tests;

/// <summary>A dropped HTTP transfer leaves a metadata-backed part that the next attempt resumes
/// with a range request; a changed validator restarts clean, and a failed digest discards it.</summary>
public sealed class ContentFetcherResumeTests
{
    private static readonly byte[] Payload = BuildPayload(1000);

    [Fact]
    public async Task ResumesFromTheVerifiedPartAfterADroppedConnection()
    {
        using var tree = new TempTree();
        var ranges = new List<string?>();
        var ifRanges = new List<string?>();
        var checksum = Sha256(Payload);
        var handler = new ScriptedHandler(request =>
        {
            ranges.Add(request.Headers.Range?.ToString());
            ifRanges.Add(request.Headers.IfRange?.ToString());
            return ranges.Count == 1
                ? Dropped(Payload, 400, "\"v1\"")
                : Partial(Payload[400..], 400, Payload.Length, "\"v1\"");
        });
        using var http = new HttpClient(handler);
        var fetcher = new ContentFetcher(http);
        var destination = tree.PathOf("target.bin");
        var request = new ContentRequest(
            new Uri("https://example.test/content.bin"),
            tree.PathOf("cache"),
            checksum,
            ExpectedBytes: Payload.Length);
        var part = destination + ".part";

        var first = () => fetcher.DownloadToAsync(request, destination);

        await first.Should().ThrowAsync<IOException>();
        ranges.Should().HaveCount(1);
        new FileInfo(part).Length.Should().Be(400);
        File.Exists(part + ".json").Should().BeTrue();

        var resumed = await fetcher.DownloadToAsync(request, destination);

        resumed.Checksum.Should().Be(checksum);
        resumed.Bytes.Should().Be(Payload.Length);
        (await File.ReadAllBytesAsync(destination)).Should().Equal(Payload);
        File.Exists(part).Should().BeFalse();
        File.Exists(part + ".json").Should().BeFalse();
        ranges.Should().Equal(null, "bytes=400-");
        ifRanges.Should().Equal(null, "\"v1\"");
    }

    [Fact]
    public async Task AChangedValidatorDiscardsThePartAndStartsFromZero()
    {
        using var tree = new TempTree();
        var ranges = new List<string?>();
        var checksum = Sha256(Payload);
        var handler = new ScriptedHandler(request =>
        {
            ranges.Add(request.Headers.Range?.ToString());
            return ranges.Count switch
            {
                1 => Dropped(Payload, 300, "\"v1\""),
                // The server no longer accepts the range validator and sends the whole document.
                2 => Whole(Payload, "\"v2\""),
                _ => Whole(Payload, "\"v2\""),
            };
        });
        using var http = new HttpClient(handler);
        var fetcher = new ContentFetcher(http);
        var destination = tree.PathOf("target.bin");
        var request = new ContentRequest(
            new Uri("https://example.test/content.bin"),
            tree.PathOf("cache"),
            checksum,
            ExpectedBytes: Payload.Length);

        var first = () => fetcher.DownloadToAsync(request, destination);

        await first.Should().ThrowAsync<IOException>();
        var downloaded = await fetcher.DownloadToAsync(request, destination);

        downloaded.Checksum.Should().Be(checksum);
        (await File.ReadAllBytesAsync(destination)).Should().Equal(Payload);
        ranges.Should().Equal(null, "bytes=300-", null);
    }

    [Fact]
    public async Task AChecksumMismatchDeletesThePartAndMetadata()
    {
        using var tree = new TempTree();
        var ranges = new List<string?>();
        var handler = new ScriptedHandler(request =>
        {
            ranges.Add(request.Headers.Range?.ToString());
            return ranges.Count == 1
                ? Dropped(Payload, 400, "\"v1\"")
                : Partial(Payload[400..], 400, Payload.Length, "\"v1\"");
        });
        using var http = new HttpClient(handler);
        var fetcher = new ContentFetcher(http);
        var cache = tree.PathOf("cache");
        var request = new ContentRequest(
            new Uri("https://example.test/content.bin"),
            cache,
            new string('0', 64),
            CacheExtension: "bin",
            ExpectedBytes: Payload.Length);

        var first = () => fetcher.FetchAsync(request);

        await first.Should().ThrowAsync<IOException>();
        Directory.GetFiles(cache, "*.part*").Should().NotBeEmpty();

        var second = () => fetcher.FetchAsync(request);

        await second.Should().ThrowAsync<ContentException>()
            .Where(exception => exception.Code == "content.checksum-mismatch");
        Directory.GetFiles(cache).Should().BeEmpty();
    }

    [Fact]
    public async Task ResumeFalseDiscardsThePartBeforeAskingAgain()
    {
        using var tree = new TempTree();
        var ranges = new List<string?>();
        var checksum = Sha256(Payload);
        var handler = new ScriptedHandler(request =>
        {
            ranges.Add(request.Headers.Range?.ToString());
            return ranges.Count == 1
                ? Dropped(Payload, 200, "\"v1\"")
                : Whole(Payload, "\"v1\"");
        });
        using var http = new HttpClient(handler);
        var fetcher = new ContentFetcher(http);
        var destination = tree.PathOf("target.bin");
        var request = new ContentRequest(
            new Uri("https://example.test/content.bin"),
            tree.PathOf("cache"),
            checksum,
            ExpectedBytes: Payload.Length);

        var first = () => fetcher.DownloadToAsync(request, destination);

        await first.Should().ThrowAsync<IOException>();
        var downloaded = await fetcher.DownloadToAsync(
            request with { Resume = false },
            destination);

        downloaded.Checksum.Should().Be(checksum);
        (await File.ReadAllBytesAsync(destination)).Should().Equal(Payload);
        ranges.Should().Equal(null, null);
    }

    private static HttpResponseMessage Dropped(byte[] payload, int limit, string etag)
    {
        var content = new StreamContent(new DroppingStream(payload, limit));
        content.Headers.ContentLength = payload.Length;
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    }

    private static HttpResponseMessage Whole(byte[] payload, string etag)
    {
        var content = new ByteArrayContent(payload);
        content.Headers.ContentLength = payload.Length;
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    }

    private static HttpResponseMessage Partial(
        byte[] remainder,
        long from,
        long total,
        string etag)
    {
        var content = new ByteArrayContent(remainder);
        content.Headers.ContentLength = remainder.Length;
        content.Headers.ContentRange = new ContentRangeHeaderValue(
            from, from + remainder.Length - 1, total);
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = content,
        };
        response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    }

    private static byte[] BuildPayload(int length)
    {
        var payload = new byte[length];
        for (var index = 0; index < payload.Length; index++)
            payload[index] = (byte)(index * 31 + 7);
        return payload;
    }

    private static string Sha256(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class ScriptedHandler(
        Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class DroppingStream(byte[] data, int limit) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None)
                .AsTask().GetAwaiter().GetResult();

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (_position >= limit)
                throw new IOException("The connection dropped mid-transfer.");
            var count = Math.Min(Math.Min(buffer.Length, limit - _position), data.Length - _position);
            data.AsSpan(_position, count).CopyTo(buffer.Span);
            _position += count;
            return ValueTask.FromResult(count);
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }
}
