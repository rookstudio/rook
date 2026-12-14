using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class ContentFetcherDigestTests
{
    private const string PayloadText = "payload-digest-test";
    private const string Md5Checksum = "4edb15ca81ced604400f9aa4292bd785";
    private const string BlakeChecksum =
        "60ab1d35150e655b439deda60232669817c6aff4a6fff5ccde7a28bf7abd4634";

    [Theory]
    [InlineData(ContentHashAlgorithms.Md5, Md5Checksum)]
    [InlineData(ContentHashAlgorithms.Blake2b256, BlakeChecksum)]
    public async Task FetchesHashesAndReusesCacheWithAlgorithm(
        string algorithm,
        string checksum)
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.bin");
        await File.WriteAllTextAsync(source, PayloadText);
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);
        var cache = tree.PathOf("cache");
        var destination = tree.PathOf("target.bin");

        (await ContentFetcher.HashAsync(source, algorithm)).Should().Be(checksum);
        var downloaded = await fetcher.DownloadToAsync(
            new ContentRequest(FileUri(source), cache, checksum, algorithm),
            destination);
        downloaded.Checksum.Should().Be(checksum);
        downloaded.Algorithm.Should().Be(algorithm);
        (await File.ReadAllTextAsync(destination)).Should().Be(PayloadText);

        var first = await fetcher.FetchAsync(new ContentRequest(
            FileUri(source), cache, checksum, algorithm, CacheExtension: "bin"));
        File.Delete(source);
        var second = await fetcher.FetchAsync(new ContentRequest(
            FileUri(source), cache, checksum, algorithm, CacheExtension: "bin"));

        first.Path.Should().Be(second.Path);
        first.Algorithm.Should().Be(algorithm);
        first.Checksum.Should().Be(checksum);
        second.Checksum.Should().Be(checksum);
        (await File.ReadAllTextAsync(second.Path)).Should().Be(PayloadText);
    }

    [Theory]
    [InlineData(ContentHashAlgorithms.Md5, "2b1e78d5765de9e10495a01412a1cf22")]
    [InlineData(
        ContentHashAlgorithms.Blake2b256,
        "5d0119acc3b3fb1d1e878b458ef4140eee7d2ecaec6cdbe8a095b6c2da4b06b7")]
    public async Task ResumesFromAPartWithAlgorithm(string algorithm, string checksum)
    {
        using var tree = new TempTree();
        var payload = BuildPayload(1000);
        var ranges = new List<string?>();
        var handler = new ScriptedHandler(request =>
        {
            ranges.Add(request.Headers.Range?.ToString());
            return ranges.Count == 1
                ? Dropped(payload, 400, "\"v1\"")
                : Partial(payload[400..], 400, payload.Length, "\"v1\"");
        });
        using var http = new HttpClient(handler);
        var fetcher = new ContentFetcher(http);
        var destination = tree.PathOf("target.bin");
        var request = new ContentRequest(
            new Uri("https://example.test/content.bin"),
            tree.PathOf("cache"),
            checksum,
            algorithm,
            ExpectedBytes: payload.Length);

        var downloaded = await fetcher.DownloadToAsync(request, destination);

        downloaded.Checksum.Should().Be(checksum);
        downloaded.Algorithm.Should().Be(algorithm);
        downloaded.Bytes.Should().Be(payload.Length);
        (await File.ReadAllBytesAsync(destination)).Should().Equal(payload);
        ranges.Should().Equal(null, "bytes=400-");
    }

    [Theory]
    [InlineData(ContentHashAlgorithms.Md5, Md5Checksum)]
    [InlineData(ContentHashAlgorithms.Blake2b256, BlakeChecksum)]
    public async Task RecordsAndReusesObservedDigestWithAlgorithm(
        string algorithm,
        string checksum)
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.jar");
        await File.WriteAllTextAsync(source, PayloadText);
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);
        var request = new ObservedContentRequest(
            FileUri(source),
            tree.PathOf("cache"),
            MaxBytes: 1024,
            Algorithm: algorithm,
            CacheExtension: "jar");

        var first = await fetcher.FetchObservedAsync(request);
        File.Delete(source);
        var second = await fetcher.FetchObservedAsync(request);

        first.Algorithm.Should().Be(algorithm);
        first.Checksum.Should().Be(checksum);
        second.Checksum.Should().Be(checksum);
        File.ReadAllLines(first.Path + ".observed")[0].Should().Be(algorithm);
    }

    [Fact]
    public async Task CustomDigestDelegateWorksAcrossFreshCacheAndObserved()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.bin");
        await File.WriteAllTextAsync(source, PayloadText);
        var checksum = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(PayloadText)));
        var created = 0;
        Func<IContentDigest> factory = () =>
        {
            created++;
            return new CustomSha256Digest();
        };
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);
        var cache = tree.PathOf("cache");
        var request = new ContentRequest(
            FileUri(source),
            cache,
            checksum,
            "custom-sha256",
            CacheExtension: "bin")
        {
            DigestFactory = factory,
        };

        var first = await fetcher.FetchAsync(request);
        File.Delete(source);
        var second = await fetcher.FetchAsync(request);

        first.Algorithm.Should().Be("custom-sha256");
        first.Checksum.Should().Be(checksum);
        second.Path.Should().Be(first.Path);
        second.Checksum.Should().Be(checksum);

        await File.WriteAllTextAsync(source, PayloadText);
        var observed = new ObservedContentRequest(
            FileUri(source),
            cache,
            MaxBytes: 1024,
            Algorithm: "custom-sha256",
            CacheExtension: "jar")
        {
            DigestFactory = factory,
        };
        var observedFirst = await fetcher.FetchObservedAsync(observed);
        File.Delete(source);
        var observedSecond = await fetcher.FetchObservedAsync(observed);
        observedFirst.Algorithm.Should().Be("custom-sha256");
        observedFirst.Checksum.Should().Be(checksum);
        observedSecond.Checksum.Should().Be(checksum);
        created.Should().BeGreaterThan(0);
    }

    private sealed class CustomSha256Digest : IContentDigest
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public string Algorithm => "custom-sha256";

        public int HexLength => 64;

        public void Append(ReadOnlySpan<byte> data) => _hash.AppendData(data);

        public string ComputeHex() => Convert.ToHexStringLower(_hash.GetCurrentHash());

        public void Dispose() => _hash.Dispose();
    }

    private static byte[] BuildPayload(int length)
    {
        var payload = new byte[length];
        for (var index = 0; index < payload.Length; index++)
            payload[index] = (byte)(index * 31 + 7);
        return payload;
    }

    private static HttpResponseMessage Dropped(byte[] payload, int limit, string etag)
    {
        var content = new StreamContent(new DroppingStream(payload, limit));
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

    private static Uri FileUri(string path) => new("file://" + Path.GetFullPath(path));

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
            var count = Math.Min(
                Math.Min(buffer.Length, limit - _position),
                data.Length - _position);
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
