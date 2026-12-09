using System.Security.Cryptography;
using System.Text;
using FluentAssertions;

namespace Re.GameKit.Tests;

/// <summary>Observed downloads are for catalogs that publish no digest: the host records what it
/// saw, re-verifies that record on reuse, and never presents the result as provider verification.</summary>
public sealed class ContentFetcherObservedTests
{
    [Fact]
    public async Task RecordsAnObservedDigestAndReusesTheSidecar()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.jar");
        await File.WriteAllTextAsync(source, "payload");
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);
        var request = new ObservedContentRequest(
            FileUri(source),
            tree.PathOf("cache"),
            MaxBytes: 1024,
            CacheExtension: "jar");

        var first = await fetcher.FetchObservedAsync(request);
        File.Delete(source);
        var second = await fetcher.FetchObservedAsync(request);

        first.Path.Should().Be(second.Path);
        first.Checksum.Should().Be(
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("payload"))));
        (await File.ReadAllTextAsync(second.Path)).Should().Be("payload");
        File.Exists(second.Path + ".observed").Should().BeTrue();
    }

    [Fact]
    public async Task ChangedCacheFileIsNotReused()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.jar");
        await File.WriteAllTextAsync(source, "payload");
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);
        var request = new ObservedContentRequest(
            FileUri(source),
            tree.PathOf("cache"),
            MaxBytes: 1024,
            CacheExtension: "jar");
        var first = await fetcher.FetchObservedAsync(request);
        await File.WriteAllTextAsync(first.Path, "tampered");

        var second = await fetcher.FetchObservedAsync(request);

        (await File.ReadAllTextAsync(second.Path)).Should().Be("payload");
        second.Checksum.Should().Be(first.Checksum);
    }

    [Fact]
    public async Task RefusesBytesAboveTheLimitAndLeavesNoCacheEntry()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.jar");
        await File.WriteAllTextAsync(source, "payload");
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);

        var fetch = () => fetcher.FetchObservedAsync(new ObservedContentRequest(
            FileUri(source),
            tree.PathOf("cache"),
            MaxBytes: 3,
            CacheExtension: "jar"));

        await fetch.Should().ThrowAsync<ContentException>()
            .Where(exception => exception.Code == "content.too-large");
        Directory.GetFiles(tree.PathOf("cache")).Should().BeEmpty();
    }

    [Fact]
    public async Task ExpectedSizeMustMatch()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.jar");
        await File.WriteAllTextAsync(source, "payload");
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);

        var fetch = () => fetcher.FetchObservedAsync(new ObservedContentRequest(
            FileUri(source),
            tree.PathOf("cache"),
            MaxBytes: 1024,
            ExpectedBytes: 6,
            CacheExtension: "jar"));

        await fetch.Should().ThrowAsync<ContentException>()
            .Where(exception => exception.Code == "content.size-mismatch");
    }

    [Fact]
    public async Task RequiredPolicyCannotUseTheObservedPath()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.jar");
        await File.WriteAllTextAsync(source, "payload");
        using var http = new HttpClient();
        var fetcher = new ContentFetcher(http);

        var fetch = () => fetcher.FetchObservedAsync(new ObservedContentRequest(
            FileUri(source),
            tree.PathOf("cache"),
            MaxBytes: 1024)
        {
            Policy = IntegrityPolicy.Required,
        });

        await fetch.Should().ThrowAsync<ContentException>()
            .Where(exception => exception.Code == "content.integrity-policy");
    }

    private static Uri FileUri(string path) => new("file://" + Path.GetFullPath(path));
}
