using System.IO.Compression;
using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class GamePackageArchiveTests
{
    [Fact]
    public async Task CreatesAndExtractsAZipThroughTheSharedLimits()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "one.txt"), "one");
        await File.WriteAllTextAsync(Path.Combine(source, "two.txt"), "two");
        var destination = tree.PathOf("out/package.zip");

        var created = await GamePackageArchive.CreateAsync(
            new GamePackageCreateRequest(
                destination,
                [
                    new GamePackageEntry(Path.Combine(source, "one.txt"), "data/one.txt"),
                    new GamePackageEntry(Path.Combine(source, "two.txt"), "data/two.txt"),
                ],
                [source]),
            async (zip, ct) =>
            {
                var entry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
                await using var output = entry.Open();
                await output.WriteAsync("{}"u8.ToArray(), ct);
            });

        created.Files.Should().Be(2);
        created.Bytes.Should().Be(6);
        var extracted = tree.PathOf("extracted");
        await GamePackageArchive.ExtractAsync(destination, extracted);
        (await File.ReadAllTextAsync(Path.Combine(extracted, "data", "one.txt")))
            .Should().Be("one");
        File.Exists(Path.Combine(extracted, "manifest.json")).Should().BeTrue();
    }

    [Fact]
    public async Task RefusesADestinationInsideTheSourceTree()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source");
        Directory.CreateDirectory(source);
        var file = Path.Combine(source, "one.txt");
        await File.WriteAllTextAsync(file, "one");

        var create = () => GamePackageArchive.CreateAsync(
            new GamePackageCreateRequest(
                Path.Combine(source, "package.zip"),
                [new GamePackageEntry(file, "one.txt")],
                [source]));

        await create.Should().ThrowAsync<GamePackageException>()
            .Where(exception => exception.Code == "package.destination-inside-source");
    }

    [Fact]
    public async Task RefusesATraversalArchivePath()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source");
        Directory.CreateDirectory(source);
        var file = Path.Combine(source, "one.txt");
        await File.WriteAllTextAsync(file, "one");

        var create = () => GamePackageArchive.CreateAsync(
            new GamePackageCreateRequest(
                tree.PathOf("package.zip"),
                [new GamePackageEntry(file, "../escape.txt")],
                []));

        await create.Should().ThrowAsync<PathSafetyException>();
    }

    [Fact]
    public async Task SkipsSymlinkedSourceFiles()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var tree = new TempTree();
        var source = tree.PathOf("source");
        Directory.CreateDirectory(source);
        var target = Path.Combine(source, "target.txt");
        await File.WriteAllTextAsync(target, "target");
        var link = Path.Combine(source, "link.txt");
        File.CreateSymbolicLink(link, target);

        var created = await GamePackageArchive.CreateAsync(
            new GamePackageCreateRequest(
                tree.PathOf("package.zip"),
                [
                    new GamePackageEntry(target, "target.txt"),
                    new GamePackageEntry(link, "link.txt"),
                ],
                [source]));

        created.Files.Should().Be(1);
        using var zip = ZipFile.OpenRead(tree.PathOf("package.zip"));
        zip.Entries.Select(entry => entry.FullName).Should().ContainSingle("target.txt");
    }
}
