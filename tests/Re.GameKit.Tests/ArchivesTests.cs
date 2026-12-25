using System.Buffers.Binary;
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
    public async Task ExtractsEmbeddedTildeNamedEntry()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("tilde.zip");
        CreateZip(
            archive,
            ("Wrapper/resourcepacks/HoxLand Unique Dark/textures/~icons.png",
                "tilde-icon"u8.ToArray(), 0x1A4));
        var destination = tree.PathOf("out");

        await Archives.ExtractAsync(archive, destination, stripPrefix: "Wrapper");

        var path = Path.Combine(
            destination, "resourcepacks", "HoxLand Unique Dark", "textures", "~icons.png");
        (await File.ReadAllTextAsync(path)).Should().Be("tilde-icon");
    }

    [Fact]
    public async Task RefusesHomeRelativeFirstSegmentTildeEntry()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("homerel.zip");
        CreateZip(archive, ("~/home", "x"u8.ToArray(), 0x1A4));

        var act = () => Archives.ExtractAsync(archive, tree.PathOf("out"));
        await act.Should().ThrowAsync<PathSafetyException>();
        File.Exists(tree.PathOf("home")).Should().BeFalse();
    }

    [Fact]
    public async Task RefusesSymlinkEntry()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("link.zip");
        CreateZip(archive, ("link", "target"u8.ToArray(), 0xA1FF));

        var act = () => Archives.ExtractAsync(archive, tree.PathOf("out"));
        await act.Should().ThrowAsync<ArchiveLimitException>();
    }

    [Fact]
    public async Task ExtractsSevenZipWithTheSameLimits()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("package.7z");
        await File.WriteAllBytesAsync(archive, Convert.FromBase64String(
            "N3q8ryccAAQxllSNcQAAAAAAAAAgAAAAAAAAAD15xhYBAAhhbHBoYWJldGEAAACBMweuD86xsaEJKq7TqoUmKBP7lbRiE/l82CHq649EKsW+CIBUYI0NAWNbBQBiSo7r5yJLLfsD9FQr1mHYWe0H2jdwr+51OYxDPdp7T1H3wf/XWx+iGDtPIFFDZvOWsQAAABcGDQEJZAAHCwEAASMDAQEFXQAQAAAMdgoBeHG1ZgAA"));
        var destination = tree.PathOf("out");

        var listed = await Archives.ListAsync(archive);
        listed.Select(entry => entry.Path).Should().BeEquivalentTo(["a.txt", "sub/b.txt"]);
        var all = await Archives.ReadAllAsync(archive);
        all.Single(entry => entry.Path == "a.txt").Content
            .Should().Equal("alpha"u8.ToArray());
        await Archives.ExtractAsync(archive, destination);
        (await File.ReadAllTextAsync(Path.Combine(destination, "a.txt"))).Should().Be("alpha");
        (await File.ReadAllTextAsync(Path.Combine(destination, "sub/b.txt"))).Should().Be("beta");
    }

    [Fact]
    public async Task RefusesRarBeforeParsingEntries()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("package.rar");
        await File.WriteAllBytesAsync(
            archive, [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00, 0x00, 0x00, 0x00]);

        var act = () => Archives.ReadAllAsync(archive);

        var error = (await act.Should().ThrowAsync<ArchiveUnsupportedException>()).Which;
        error.Format.Should().Be("rar");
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
    public async Task ExtractsARelativeTarSymbolicLink()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var archive = tree.PathOf("links.tar");
        await CreateTarWithSymlinkAsync(
            archive,
            [("lib64/libwine.so.1.0", "binary"u8.ToArray())],
            ("lib64/libwine.so.1", "libwine.so.1.0"));
        var destination = tree.PathOf("out");

        await Archives.ExtractAsync(
            archive,
            destination,
            new ArchiveLimits { RejectLinks = false, AllowRelativeLinks = true });

        var link = Path.Combine(destination, "lib64", "libwine.so.1");
        new FileInfo(link).LinkTarget.Should().Be("libwine.so.1.0");
        File.ReadAllText(Path.Combine(destination, "lib64", "libwine.so.1.0"))
            .Should().Be("binary");
    }

    [Fact]
    public async Task RefusesATarSymbolicLinkThatEscapesTheRoot()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var outside = tree.PathOf("outside");
        Directory.CreateDirectory(outside);
        var archive = tree.PathOf("escape.tar");
        await CreateTarWithSymlinkAsync(
            archive,
            [("nested/seed.txt", "seed"u8.ToArray())],
            ("nested/link", "../../outside/created"));
        var destination = tree.PathOf("out");

        var act = () => Archives.ExtractAsync(
            archive,
            destination,
            new ArchiveLimits { RejectLinks = false, AllowRelativeLinks = true });

        await act.Should().ThrowAsync<PathSafetyException>();
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
        File.Exists(Path.Combine(destination, "nested", "link")).Should().BeFalse();
    }

    [Fact]
    public async Task RefusesALinkChainThatEscapesThroughAStagedLink()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var outside = tree.PathOf("outside");
        Directory.CreateDirectory(outside);
        var archive = tree.PathOf("chain.tar");
        await CreateTarWithSymlinkAsync(
            archive,
            [],
            ("a/link", ".."),
            ("x", "a/link/../.."));
        var destination = tree.PathOf("out");

        var act = () => Archives.ExtractAsync(
            archive,
            destination,
            new ArchiveLimits { RejectLinks = false, AllowRelativeLinks = true });

        await act.Should().ThrowAsync<PathSafetyException>();
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
        Directory.EnumerateFileSystemEntries(destination).Should().BeEmpty();
        File.Exists(tree.PathOf("x")).Should().BeFalse();
        File.Exists(tree.PathOf("a")).Should().BeFalse();
    }

    [Fact]
    public async Task ExtractsALinkChainThatStaysInsideTheRoot()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var archive = tree.PathOf("chain.tar");
        await CreateTarWithSymlinkAsync(
            archive,
            [("lib64/libwine.so.1.0", "binary"u8.ToArray())],
            ("lib64/libwine.so.1", "libwine.so.1.0"),
            ("lib64/libwine.so", "libwine.so.1"));
        var destination = tree.PathOf("out");

        await Archives.ExtractAsync(
            archive,
            destination,
            new ArchiveLimits { RejectLinks = false, AllowRelativeLinks = true });

        var final = File.ResolveLinkTarget(
            Path.Combine(destination, "lib64", "libwine.so"),
            returnFinalTarget: true);
        final.Should().NotBeNull();
        var resolved = Path.GetFullPath(final!.FullName);
        resolved.Should().Be(
            Path.GetFullPath(Path.Combine(destination, "lib64", "libwine.so.1.0")));
        PathSafety.IsWithin(destination, resolved).Should().BeTrue();
        File.ReadAllText(resolved).Should().Be("binary");
    }

    [Fact]
    public async Task ExtractsARelativeParentLinkInsideTheRoot()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var archive = tree.PathOf("parent.tar");
        await CreateTarWithSymlinkAsync(
            archive,
            [("a/file", "inside"u8.ToArray())],
            ("a/b/link", "../file"));
        var destination = tree.PathOf("out");

        await Archives.ExtractAsync(
            archive,
            destination,
            new ArchiveLimits { RejectLinks = false, AllowRelativeLinks = true });

        var link = Path.Combine(destination, "a", "b", "link");
        new FileInfo(link).LinkTarget.Should().Be("../file");
        File.ReadAllText(link).Should().Be("inside");
    }

    [Fact]
    public async Task ExtractsAZeroLengthTarEntry()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("empty.tar");
        await CreateTarAsync(archive, ("empty.txt", []));
        var destination = tree.PathOf("out");

        await Archives.ExtractAsync(archive, destination);

        var path = Path.Combine(destination, "empty.txt");
        File.Exists(path).Should().BeTrue();
        new FileInfo(path).Length.Should().Be(0);
    }

    [Fact]
    public async Task ExtractsAnEntryNameNearTheFileSystemLimit()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("long.tar");
        var name = new string('a', 240) + ".txt";
        await CreatePaxTarAsync(archive, (name, "x"u8.ToArray()));
        var destination = tree.PathOf("out");

        await Archives.ExtractAsync(archive, destination);

        File.Exists(Path.Combine(destination, name)).Should().BeTrue();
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

    [Fact]
    public void RejectsEntryThatExpandsPastTotalDespiteLowDeclaredLength()
    {
        // ZipArchiveEntry.Open bounds a stored entry by the size it trusts, and different runtime
        // patches disagree on which header wins. Exercise the shared bounded stream directly so
        // the invariant does not depend on that runtime detail.
        using var input = new MemoryStream(new byte[4096]);
        using var bounded = new Archives.BoundedEntryStream(
            input,
            declaredLength: 16,
            new Archives.ArchiveBudget(new ArchiveLimits
            {
                MaxEntryBytes = 8192,
                MaxTotalBytes = 512,
            }),
            "payload");
        var buffer = new byte[8192];

        var act = () =>
        {
            while (bounded.Read(buffer, 0, buffer.Length) > 0)
            {
            }
        };

        act.Should().Throw<ArchiveLimitException>()
            .WithMessage("*expanded beyond its declared length*");
    }

    [Fact]
    public void EnforcesTotalLimitAcrossEntries()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("total.zip");
        CreateZip(archive, ("a", new byte[64], 0x1A4), ("b", new byte[64], 0x1A4));
        var bytes = File.ReadAllBytes(archive);

        var act = () => Archives.ReadAll(
            bytes,
            new ArchiveLimits { MaxEntryBytes = 64, MaxTotalBytes = 100 });

        act.Should().Throw<ArchiveLimitException>()
            .WithMessage("*total limit*");
    }

    [Fact]
    public async Task EnforcesTotalLimitAcrossEntriesWhenReadingAsync()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("total-async.zip");
        CreateZip(archive, ("a", new byte[64], 0x1A4), ("b", new byte[64], 0x1A4));

        var act = () => Archives.ReadAllAsync(
            archive,
            new ArchiveLimits { MaxEntryBytes = 64, MaxTotalBytes = 100 });

        await act.Should().ThrowAsync<ArchiveLimitException>()
            .WithMessage("*total limit*");
    }

    [Fact]
    public async Task ExtractionSharesTotalLimitAcrossEntries()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("extract-total.zip");
        CreateZip(archive, ("a", new byte[64], 0x1A4), ("b", new byte[64], 0x1A4));

        var act = () => Archives.ExtractAsync(
            archive,
            tree.PathOf("out"),
            new ArchiveLimits { MaxEntryBytes = 64, MaxTotalBytes = 100 });

        await act.Should().ThrowAsync<ArchiveLimitException>()
            .WithMessage("*total limit*");
    }

    [Fact]
    public void EnforcesPerEntryLimitWhenReading()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("big.zip");
        CreateZip(archive, ("big", new byte[128], 0x1A4));
        var bytes = File.ReadAllBytes(archive);

        var act = () => Archives.ReadAll(
            bytes,
            new ArchiveLimits { MaxEntryBytes = 64, MaxTotalBytes = 1024 });

        act.Should().Throw<ArchiveLimitException>()
            .WithMessage("*larger than the configured limit*");
    }

    [Fact]
    public void ReadAllSucceedsWithinLimits()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("ok.zip");
        CreateZip(archive, ("a", "alpha"u8.ToArray(), 0x1A4), ("b", "beta"u8.ToArray(), 0x1A4));
        var bytes = File.ReadAllBytes(archive);

        var entries = Archives.ReadAll(
            bytes,
            new ArchiveLimits { MaxEntryBytes = 16, MaxTotalBytes = 16 });

        entries.Should().HaveCount(2);
        entries[0].Path.Should().Be("a");
        entries[0].Content.Should().Equal("alpha"u8.ToArray());
        entries[1].Path.Should().Be("b");
        entries[1].Content.Should().Equal("beta"u8.ToArray());
    }

    [Fact]
    public async Task ReadAllAsyncSucceedsWithinLimits()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("ok-async.zip");
        CreateZip(archive, ("a", "alpha"u8.ToArray(), 0x1A4), ("b", "beta"u8.ToArray(), 0x1A4));

        var entries = await Archives.ReadAllAsync(
            archive,
            new ArchiveLimits { MaxEntryBytes = 16, MaxTotalBytes = 16 });

        entries.Should().HaveCount(2);
        entries[0].Content.Should().Equal("alpha"u8.ToArray());
        entries[1].Content.Should().Equal("beta"u8.ToArray());
    }

    [Fact]
    public void ExtractsZipSynchronously()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("sync.zip");
        CreateZip(archive, ("dir/file.txt", "sync"u8.ToArray(), 0x1A4));
        var destination = tree.PathOf("out");

        Archives.Extract(archive, destination);

        File.ReadAllText(Path.Combine(destination, "dir", "file.txt")).Should().Be("sync");
    }

    [Fact]
    public void CreatesEmptyDirectoryEntries()
    {
        using var tree = new TempTree();
        var package = tree.PathOf("package");
        Directory.CreateDirectory(Path.Combine(package, "empty"));
        Directory.CreateDirectory(Path.Combine(package, "nested"));
        File.WriteAllText(Path.Combine(package, "nested", "file.txt"), "x");
        var archive = tree.PathOf("dirs.zip");
        ZipFile.CreateFromDirectory(package, archive);
        var destination = tree.PathOf("out");

        Archives.Extract(archive, destination);

        Directory.Exists(Path.Combine(destination, "empty")).Should().BeTrue();
        File.ReadAllText(Path.Combine(destination, "nested", "file.txt")).Should().Be("x");
    }

    [Fact]
    public async Task RefusesAPreExistingSymlinkedSubdirectory()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var outside = tree.PathOf("outside");
        Directory.CreateDirectory(outside);
        var destination = tree.PathOf("out");
        Directory.CreateDirectory(destination);
        Directory.CreateSymbolicLink(Path.Combine(destination, "sub"), outside);
        var archive = tree.PathOf("nested.zip");
        CreateZip(archive, ("sub/file.txt", "x"u8.ToArray(), 0x1A4));

        var act = () => Archives.ExtractAsync(archive, destination);

        await act.Should().ThrowAsync<PathSafetyException>();
        File.Exists(Path.Combine(outside, "file.txt")).Should().BeFalse();
        Directory.GetFiles(outside).Should().BeEmpty();
    }

    [Fact]
    public async Task RefusesASymlinkedRelativeDestinationBelowTheRoot()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var root = tree.PathOf("root");
        var outside = tree.PathOf("outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(root, "linked"), outside);
        var archive = tree.PathOf("payload.zip");
        CreateZip(archive, ("file.txt", "x"u8.ToArray(), 0x1A4));

        var act = () => Archives.ExtractAsync(archive, root, "linked");

        await act.Should().ThrowAsync<PathSafetyException>();
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
    }

    [Fact]
    public async Task ExtractsBelowANestedRelativeDestination()
    {
        using var tree = new TempTree();
        var root = tree.PathOf("root");
        Directory.CreateDirectory(root);
        var archive = tree.PathOf("nested.zip");
        CreateZip(archive, ("file.txt", "nested"u8.ToArray(), 0x1A4));

        await Archives.ExtractAsync(archive, root, "game/data");

        File.ReadAllText(Path.Combine(root, "game", "data", "file.txt")).Should().Be("nested");
        Directory.Exists(tree.PathOf("game")).Should().BeFalse();
    }

    [Fact]
    public async Task FailedExtractionLeavesNoTargetsOrTemps()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("partial.zip");
        CreateZip(
            archive,
            ("good.txt", "ok"u8.ToArray(), 0x1A4),
            ("../escape", "x"u8.ToArray(), 0x1A4));
        var destination = tree.PathOf("out");

        var act = () => Archives.ExtractAsync(archive, destination);

        await act.Should().ThrowAsync<PathSafetyException>();
        File.Exists(Path.Combine(destination, "good.txt")).Should().BeFalse();
        Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Should().BeEmpty();
        File.Exists(tree.PathOf("escape")).Should().BeFalse();
    }

    [Fact]
    public async Task ReadsAPlainTarWhoseFirstEntryStartsWithPk()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("pk.tar");
        await CreateTarAsync(archive, ("PKG/mod.txt", "hello"u8.ToArray()));

        (await Archives.ListAsync(archive)).Should().ContainSingle()
            .Which.Path.Should().Be("PKG/mod.txt");
        var destination = tree.PathOf("out");
        await Archives.ExtractAsync(archive, destination);
        File.ReadAllText(Path.Combine(destination, "PKG", "mod.txt")).Should().Be("hello");
    }

    [Fact]
    public async Task DetectsAZipWithAPkPrefixedStub()
    {
        using var tree = new TempTree();
        var source = tree.PathOf("source.zip");
        CreateZip(source, ("stub/file.txt", "stubbed"u8.ToArray(), 0x1A4));
        var archive = tree.PathOf("stubbed.zip");
        PrependStub(source, archive, "PK!!"u8.ToArray());

        (await Archives.ListAsync(archive)).Should().ContainSingle()
            .Which.Path.Should().Be("stub/file.txt");
        var destination = tree.PathOf("out");
        await Archives.ExtractAsync(archive, destination);
        File.ReadAllText(Path.Combine(destination, "stub", "file.txt")).Should().Be("stubbed");
    }

    [Fact]
    public async Task ExtractedWorldWritableModeLosesGroupAndOtherWrite()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var tree = new TempTree();
        var archive = tree.PathOf("writable.zip");
        CreateZip(archive, ("helper", "#!/bin/sh\nexit 0\n"u8.ToArray(), 0x1FF));
        var destination = tree.PathOf("out");

        await Archives.ExtractAsync(archive, destination);

        var mode = File.GetUnixFileMode(Path.Combine(destination, "helper"));
        (mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)).Should().Be(
            (UnixFileMode)0,
            "another local account must not be able to rewrite admitted content");
        (mode & (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute))
            .Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                "the owner still needs to read, write and execute it");
    }

    [Fact]
    public async Task TypeOnlyZipExternalAttributesKeepReadablePermissions()
    {
        using var tree = new TempTree();
        var archive = tree.PathOf("type-only.zip");
        CreateZip(archive, ("file.txt", "readable"u8.ToArray(), 0x8000));
        var destination = tree.PathOf("out");

        await Archives.ExtractAsync(archive, destination);

        var path = Path.Combine(destination, "file.txt");
        File.ReadAllText(path).Should().Be("readable");
        if (!OperatingSystem.IsWindows())
        {
            var mode = (int)File.GetUnixFileMode(path) & 0x1FF;
            mode.Should().NotBe(0);
            (mode & 0x100).Should().Be(0x100);
        }
    }

    private static void PrependStub(string source, string destination, byte[] stub)
    {
        var bytes = File.ReadAllBytes(source);
        var span = bytes.AsSpan();
        ReadOnlySpan<byte> eocdSignature = [0x50, 0x4B, 0x05, 0x06];
        ReadOnlySpan<byte> centralSignature = [0x50, 0x4B, 0x01, 0x02];
        var eocd = span.LastIndexOf(eocdSignature);
        if (eocd < 0)
            throw new InvalidOperationException("The ZIP end of central directory is missing.");
        var centralOffset = BinaryPrimitives.ReadUInt32LittleEndian(span[(eocd + 16)..]);
        BinaryPrimitives.WriteUInt32LittleEndian(
            span[(eocd + 16)..],
            centralOffset + (uint)stub.Length);
        var position = (int)centralOffset;
        while (position + 46 <= bytes.Length
            && span.Slice(position, 4).SequenceEqual(centralSignature))
        {
            var localOffset = BinaryPrimitives.ReadUInt32LittleEndian(span[(position + 42)..]);
            BinaryPrimitives.WriteUInt32LittleEndian(
                span[(position + 42)..],
                localOffset + (uint)stub.Length);
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(span[(position + 28)..]);
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(span[(position + 30)..]);
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(span[(position + 32)..]);
            position += 46 + nameLength + extraLength + commentLength;
        }
        using var output = File.Create(destination);
        output.Write(stub);
        output.Write(bytes);
    }

    private static void CreateZip(
        string path,
        params (string Name, byte[] Content, int Mode)[] entries)
        => CreateZip(path, CompressionLevel.Optimal, entries);

    private static void CreateZip(
        string path,
        CompressionLevel compression,
        params (string Name, byte[] Content, int Mode)[] entries)
    {
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, content, mode) in entries)
        {
            var entry = zip.CreateEntry(name, compression);
            entry.ExternalAttributes = mode << 16;
            using var output = entry.Open();
            output.Write(content);
        }
    }

    private static async Task CreateTarAsync(
        string path,
        params (string Name, byte[] Content)[] entries)
    {
        await using var file = File.Create(path);
        await using var tar = new TarWriter(file, leaveOpen: false);
        foreach (var (name, content) in entries)
            await tar.WriteEntryAsync(new UstarTarEntry(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(content),
            }, cancellationToken: default);
    }

    private static async Task CreateTarWithSymlinkAsync(
        string path,
        (string Name, byte[] Content)[] files,
        params (string Path, string Target)[] links)
    {
        await using var file = File.Create(path);
        await using var tar = new TarWriter(file, leaveOpen: false);
        foreach (var (name, content) in files)
            await tar.WriteEntryAsync(new UstarTarEntry(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(content),
            }, cancellationToken: default);
        foreach (var (linkPath, linkTarget) in links)
            await tar.WriteEntryAsync(
                new UstarTarEntry(TarEntryType.SymbolicLink, linkPath) { LinkName = linkTarget },
                cancellationToken: default);
    }

    private static async Task CreatePaxTarAsync(
        string path,
        params (string Name, byte[] Content)[] entries)
    {
        await using var file = File.Create(path);
        await using var tar = new TarWriter(file, leaveOpen: false);
        foreach (var (name, content) in entries)
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(content),
            }, cancellationToken: default);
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
