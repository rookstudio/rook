using System.IO.Hashing;
using System.Security.Cryptography;
using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class ContentHashingTests
{
    [Fact]
    public async Task MultiHashMatchesTheBclPrimitives()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("payload.bin");
        var bytes = "payload"u8.ToArray();
        await File.WriteAllBytesAsync(path, bytes);

        var digests = await ContentHashes.ComputeAllAsync(
            path,
            [ContentHashAlgorithms.Sha256, ContentHashAlgorithms.Md5,
                ContentHashAlgorithms.XxHash3]);

        digests[ContentHashAlgorithms.Sha256]
            .Should().Be(AtomicFile.Sha256File(path));
        digests[ContentHashAlgorithms.Md5]
            .Should().Be(Convert.ToHexStringLower(MD5.HashData(bytes)));
        digests[ContentHashAlgorithms.XxHash3]
            .Should().Be(XxHash3.HashToUInt64(bytes).ToString("x16"));
    }

    [Fact]
    public async Task KnownFileIndexMatchesBySizeAndDigestAndRoundTrips()
    {
        using var tree = new TempTree();
        var first = tree.PathOf("first.bin");
        var second = tree.PathOf("second.bin");
        var other = tree.PathOf("other.bin");
        await File.WriteAllTextAsync(first, "payload");
        await File.WriteAllTextAsync(second, "payload");
        await File.WriteAllTextAsync(other, "different");
        var digests = await ContentHashes.ComputeAllAsync(
            first, [ContentHashAlgorithms.Sha256, ContentHashAlgorithms.Md5]);
        var index = new ContentKnownFileIndex();
        index.Add(new ContentKnownFile("known:first", new FileInfo(first).Length, digests));

        var byMd5 = await index.MatchAsync(second, [ContentHashAlgorithms.Md5]);
        byMd5.Should().ContainSingle().Which.Id.Should().Be("known:first");
        (await index.MatchAsync(other, [ContentHashAlgorithms.Md5])).Should().BeEmpty();
        index.FindBySize(new FileInfo(first).Length).Should().HaveCount(1);

        var saved = tree.PathOf("known-files.json");
        index.Save(saved);
        var loaded = ContentKnownFileIndex.Load(saved);

        loaded.Count.Should().Be(1);
        (await loaded.MatchAsync(second, [ContentHashAlgorithms.Sha256]))
            .Should().ContainSingle().Which.Id.Should().Be("known:first");
    }

    [Fact]
    public void InvalidDigestAndAlgorithmAreRefused()
    {
        var index = new ContentKnownFileIndex();
        var act = () => index.Add(new ContentKnownFile(
            "bad", 1, new Dictionary<string, string> { ["md5"] = "not-md5" }));

        act.Should().Throw<ArgumentException>();

        FluentActions.Awaiting(() => ContentHashes.ComputeAsync(
                "missing", "sha1"))
            .Should().ThrowAsync<ArgumentException>();
    }
}
