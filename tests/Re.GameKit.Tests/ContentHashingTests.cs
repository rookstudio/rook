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
                ContentHashAlgorithms.XxHash3, ContentHashAlgorithms.Blake2b256]);

        digests[ContentHashAlgorithms.Sha256]
            .Should().Be(AtomicFile.Sha256File(path));
        digests[ContentHashAlgorithms.Md5]
            .Should().Be(Convert.ToHexStringLower(MD5.HashData(bytes)));
        digests[ContentHashAlgorithms.XxHash3]
            .Should().Be(XxHash3.HashToUInt64(bytes).ToString("x16"));
        digests[ContentHashAlgorithms.Blake2b256]
            .Should().Be("3cf2d09da453bbdd6b68d8a1acd5f15ba23ba46d4ff087592b3d319432500a50");
        digests[ContentHashAlgorithms.Blake2b256].Should().HaveLength(64);
    }

    [Fact]
    public async Task IncrementalDigestsMatchFileHashesAndHexLengths()
    {
        var bytes = "payload"u8.ToArray();
        foreach (var algorithm in new[]
                 {
                     ContentHashAlgorithms.Sha256,
                     ContentHashAlgorithms.Md5,
                     ContentHashAlgorithms.XxHash3,
                     ContentHashAlgorithms.Blake2b256,
                 })
        {
            using var digest = ContentDigests.Create(algorithm);
            digest.Algorithm.Should().Be(ContentHashes.Normalize(algorithm));
            digest.HexLength.Should().Be(ContentDigests.HexLength(algorithm));
            digest.Append(bytes.AsSpan(0, 3));
            digest.Append(bytes.AsSpan(3));
            var first = digest.ComputeHex();
            first.Should().HaveLength(digest.HexLength);
            digest.ComputeHex().Should().Be(first);
            using var stream = new MemoryStream(bytes);
            (await ContentHashes.ComputeAsync(stream, algorithm)).Should().Be(first);
        }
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
            first,
            [ContentHashAlgorithms.Sha256, ContentHashAlgorithms.Md5,
                ContentHashAlgorithms.Blake2b256]);
        var index = new ContentKnownFileIndex();
        index.Add(new ContentKnownFile("known:first", new FileInfo(first).Length, digests));

        var byMd5 = await index.MatchAsync(second, [ContentHashAlgorithms.Md5]);
        byMd5.Should().ContainSingle().Which.Id.Should().Be("known:first");
        var byBlake = await index.MatchAsync(second, [ContentHashAlgorithms.Blake2b256]);
        byBlake.Should().ContainSingle().Which.Id.Should().Be("known:first");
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
    public async Task InvalidDigestAndAlgorithmAreRefused()
    {
        using var tree = new TempTree();
        var existing = tree.PathOf("existing.bin");
        await File.WriteAllTextAsync(existing, "payload");
        var index = new ContentKnownFileIndex();
        var act = () => index.Add(new ContentKnownFile(
            "bad", 1, new Dictionary<string, string> { ["md5"] = "not-md5" }));

        act.Should().Throw<ArgumentException>();

        await FluentActions.Awaiting(() => ContentHashes.ComputeAsync(
                existing, "sha1"))
            .Should().ThrowAsync<ArgumentException>();
        Action unknownCreate = () => ContentDigests.Create("unknown");
        Action unknownLength = () => ContentDigests.HexLength("unknown");
        Action unknownNormalize = () => ContentDigests.Normalize("unknown");
        unknownCreate.Should().Throw<ArgumentException>();
        unknownLength.Should().Throw<ArgumentException>();
        unknownNormalize.Should().Throw<ArgumentException>();
        index.Add(new ContentKnownFile(
            "blake", 1,
            new Dictionary<string, string>
            {
                [ContentHashAlgorithms.Blake2b256] = new string('b', 64),
            }));
        index.Add(new ContentKnownFile(
            "blake", 2,
            new Dictionary<string, string>
            {
                [ContentHashAlgorithms.Blake2b256] = new string('B', 64).ToLowerInvariant(),
            }));
        index.FindBySize(2).Should().ContainSingle()
            .Which.Digests[ContentHashAlgorithms.Blake2b256].Should().Be(new string('b', 64));
    }
}
