using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class ArchivesTests
{
    [Fact]
    public async Task ExtractsZipBelowDestinationAndRestoresMode()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("package.zip");
        CreateZip(archive, ("Client/HytaleClient", "binary"u8.ToArray(), 0x1ED));
        var destination = tree.PathOf("out");

        await Archives.ExtractAsync(archive, destination);
        var client = Path.Combine(destination, "Client", "HytaleClient");
        (await File.ReadAllTextAsync(client)).Should().Be("binary");
        if (!OperatingSystem.IsWindows())
            ((int)File.GetUnixFileMode(client) & 0x1FF).Should().Be(0x1ED);
    }

    [Fact]
    public async Task RejectsTraversalEntry()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("evil.zip");
        CreateZip(archive, ("../escape", "x"u8.ToArray(), 0x1A4));

        var act = () => Archives.ExtractAsync(archive, tree.PathOf("out"));
        await act.Should().ThrowAsync<PathSafetyException>();
        File.Exists(tree.PathOf("escape")).Should().BeFalse();
    }

    [Fact]
    public async Task RejectsSymlinkEntry()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("link.zip");
        CreateZip(archive, ("link", "target"u8.ToArray(), 0xA1FF));

        var act = () => Archives.ExtractAsync(archive, tree.PathOf("out"));
        await act.Should().ThrowAsync<ArchiveLimitException>();
    }

    [Fact]
    public async Task EnforcesEntryLimit()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("many.zip");
        CreateZip(archive, ("a", [1], 0x1A4), ("b", [2], 0x1A4));
        var act = () => Archives.ListAsync(archive, new ArchiveLimits { MaxEntries = 1 });
        await act.Should().ThrowAsync<ArchiveLimitException>();
    }

    [Fact]
    public async Task ReadsAndExtractsTarGzip()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("package.tar.gz");
        await CreateTarGzipAsync(archive, ("mods/mod.txt", "hello"u8.ToArray()));
        var destination = tree.PathOf("out");

        (await Archives.ReadAllAsync(archive)).Should().ContainSingle()
            .Which.Path.Should().Be("mods/mod.txt");
        await Archives.ExtractAsync(archive, destination);
        (await File.ReadAllTextAsync(Path.Combine(destination, "mods", "mod.txt")))
            .Should().Be("hello");
    }

    [Fact]
    public async Task StripsPrefixAndSkipsOutsideEntries()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("wrapper.zip");
        CreateZip(
            archive,
            ("Wrapper/Client/game", "ok"u8.ToArray(), 0x1A4),
            ("README", "no"u8.ToArray(), 0x1A4));
        var destination = tree.PathOf("out");

        await Archives.ExtractAsync(archive, destination, stripPrefix: "Wrapper");
        File.Exists(Path.Combine(destination, "Client", "game")).Should().BeTrue();
        File.Exists(Path.Combine(destination, "README")).Should().BeFalse();
    }

    private static void CreateZip(
        string path,
        params (string Name, byte[] Content, int Mode)[] entries)
    {
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, content, mode) in entries)
        {
            var entry = zip.CreateEntry(name);
            entry.ExternalAttributes = mode << 16;
            using var output = entry.Open();
            output.Write(content);
        }
    }

    private static async Task CreateTarGzipAsync(
        string path,
        params (string Name, byte[] Content)[] entries)
    {
        await using var file = File.Create(path);
        await using var gzip = new GZipStream(file, CompressionMode.Compress);
        await using var tar = new TarWriter(gzip, leaveOpen: false);
        foreach (var (name, content) in entries)
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(content),
            }, cancellationToken: default);
    }
}
