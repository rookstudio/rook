using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class ContentFetcherTests
{
    [Fact]
    public async Task FetchesFileIntoVerifiedCacheAndReusesIt()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.bin");
        await File.WriteAllTextAsync(source, "payload");
        var checksum = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(source)));
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);

        var first = await fetcher.FetchAsync(new ContentRequest(
            FileUri(source), tree.PathOf("cache"), checksum, CacheExtension: "bin"));
        var second = await fetcher.FetchAsync(new ContentRequest(
            FileUri(source), tree.PathOf("cache"), checksum, CacheExtension: "bin"));

        first.Path.Should().Be(second.Path);
        (await File.ReadAllTextAsync(first.Path)).Should().Be("payload");
        first.Bytes.Should().Be(7);
        first.Checksum.Should().Be(checksum);
    }

    [Fact]
    public async Task RejectsChecksumMismatchAndLeavesNoCacheEntry()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.bin");
        await File.WriteAllTextAsync(source, "payload");
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);

        var act = () => fetcher.FetchAsync(new ContentRequest(
            FileUri(source),
            tree.PathOf("cache"),
            new string('0', 64),
            CacheExtension: "bin"));

        await act.Should().ThrowAsync<ContentException>()
            .Where(exception => exception.Code == "content.checksum-mismatch");
        Directory.Exists(tree.PathOf("cache")).Should().BeTrue();
        Directory.GetFiles(tree.PathOf("cache")).Should().BeEmpty();
    }

    [Fact]
    public async Task RejectsMissingFileWhenNotAllowed()
    {
        using var tree = new TempTree();
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);
        var source = tree.PathOf("source.bin");
        await File.WriteAllTextAsync(source, "payload");
        var checksum = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(source)));

        var act = () => fetcher.FetchAsync(new ContentRequest(
            FileUri(source),
            tree.PathOf("cache"),
            checksum,
            AllowFileUri: false));

        await act.Should().ThrowAsync<ContentException>()
            .Where(exception => exception.Code == "content.file-not-allowed");
    }

    [Fact]
    public async Task APartSymlinkIsRemovedRatherThanWrittenThrough()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var source = tree.PathOf("source.bin");
        await File.WriteAllTextAsync(source, "payload");
        var checksum = Convert.ToHexStringLower(
            SHA256.HashData(await File.ReadAllBytesAsync(source)));
        var outside = tree.PathOf("outside.txt");
        await File.WriteAllTextAsync(outside, "sentinel");
        var destination = tree.PathOf("target.bin");
        File.CreateSymbolicLink(destination + ".part", outside);
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);

        var downloaded = await fetcher.DownloadToAsync(
            new ContentRequest(FileUri(source), tree.PathOf("cache"), checksum),
            destination);

        downloaded.Checksum.Should().Be(checksum);
        (await File.ReadAllTextAsync(destination)).Should().Be("payload");
        (await File.ReadAllTextAsync(outside)).Should().Be("sentinel",
            "a link at the part path must be replaced, never followed");
        File.Exists(destination + ".part").Should().BeFalse();
    }

    [Fact]
    public async Task AConcurrentTransferOfTheSameDestinationIsRefusedBeforeItCanClobberThePart()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.bin");
        await File.WriteAllTextAsync(source, "payload");
        var checksum = Convert.ToHexStringLower(
            SHA256.HashData(await File.ReadAllBytesAsync(source)));
        var destination = tree.PathOf("target.bin");
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);

        using var held = ContentFetcher.AcquireTransferLock(destination);
        var act = () => fetcher.DownloadToAsync(
            new ContentRequest(FileUri(source), tree.PathOf("cache"), checksum),
            destination);

        (await act.Should().ThrowAsync<ContentException>())
            .Which.Code.Should().Be("content.part-busy");
        File.Exists(destination).Should().BeFalse();
        File.Exists(destination + ".part").Should().BeFalse();
    }

    [Fact]
    public async Task VerifiesABodyReadFromARealLoopbackSocket()
    {
        using var tree = new TempTree();
        var payload = "payload-over-a-real-socket"u8.ToArray();
        var checksum = Convert.ToHexStringLower(SHA256.HashData(payload));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            await ReadRequestAsync(stream);
            var head = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Length: " + payload.Length
                + "\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head);
            await stream.WriteAsync(payload);
        });

        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);
        var result = await fetcher.FetchAsync(new ContentRequest(
            new Uri($"http://127.0.0.1:{port}/content.bin"),
            tree.PathOf("cache"),
            checksum,
            ExpectedBytes: payload.Length,
            CacheExtension: "bin"));
        await server;

        result.Checksum.Should().Be(checksum);
        (await File.ReadAllBytesAsync(result.Path)).Should().Equal(payload);
    }

    [Fact]
    public async Task SendsConfiguredHeadersOnTheDownloadRequest()
    {
        using var tree = new TempTree();
        var payload = "header-payload"u8.ToArray();
        var checksum = Convert.ToHexStringLower(SHA256.HashData(payload));
        string? seen = null;
        using var handler = new HeaderHandler(request =>
        {
            seen = request.Headers.TryGetValues("X-Mirror-Token", out var values)
                ? values.Single()
                : null;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            };
        });
        using var http = new HttpClient(handler);
        var fetcher = new ContentFetcher(http);

        var result = await fetcher.FetchAsync(new ContentRequest(
            new Uri("https://mirror.test/content.bin"),
            tree.PathOf("cache"),
            checksum,
            ExpectedBytes: payload.Length,
            CacheExtension: "bin")
        {
            Options = new ContentFetchOptions
            {
                Headers = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["X-Mirror-Token"] = "mirror-token",
                },
            },
        });

        seen.Should().Be("mirror-token");
        (await File.ReadAllBytesAsync(result.Path)).Should().Equal(payload);
    }

    private sealed class HeaderHandler(
        Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private static async Task ReadRequestAsync(NetworkStream stream)
    {
        var buffer = new byte[1024];
        var seen = new StringBuilder();
        while (!seen.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0)
                return;
            seen.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }
    }

    private static Uri FileUri(string path) => new("file://" + Path.GetFullPath(path));
}
