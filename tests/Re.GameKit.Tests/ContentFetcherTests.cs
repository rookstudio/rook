using System.Security.Cryptography;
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

    private static Uri FileUri(string path) => new("file://" + Path.GetFullPath(path));
}
