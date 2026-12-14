using System.Text.Json;
using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class AtomicFileTests
{
    [Fact]
    public async Task WritesAndReplacesWithoutLeavingTemporaryFiles()
    {
        using var tree = new TempTree();
        var path = Path.Combine(tree.Root, "nested", "state.json");

        await AtomicFile.WriteAsync(path, "one"u8.ToArray());
        await AtomicFile.WriteAsync(path, "two"u8.ToArray());

        (await File.ReadAllTextAsync(path)).Should().Be("two");
        Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public async Task RoundTripsJsonAndReadsMissingAsDefault()
    {
        using var tree = new TempTree();
        var path = Path.Combine(tree.Root, "value.json");
        var value = new Payload("name", [1, 2, 3]);

        await AtomicFile.WriteJsonAsync(path, value);
        var read = await AtomicFile.ReadJsonAsync<Payload>(path);
        read.Should().NotBeNull();
        read!.Name.Should().Be(value.Name);
        read.Values.Should().Equal(value.Values);
        (await AtomicFile.ReadJsonAsync<Payload>(Path.Combine(tree.Root, "missing.json")))
            .Should().BeNull();
    }

    [Fact]
    public void ReplacesASymbolicLinkWithoutWritingThroughIt()
    {
        using var tree = new TempTree();
        var outside = Path.Combine(tree.Root, "outside.txt");
        File.WriteAllText(outside, "outside");
        var link = Path.Combine(tree.Root, "state.json");
        try
        {
            File.CreateSymbolicLink(link, outside);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException
            or IOException
            or PlatformNotSupportedException)
        {
            // Some Windows runners do not grant SeCreateSymbolicLinkPrivilege to the test process.
            return;
        }

        AtomicFile.Write(link, "inside"u8);

        File.ReadAllText(outside).Should().Be("outside");
        new FileInfo(link).LinkTarget.Should().BeNull();
        File.ReadAllText(link).Should().Be("inside");
    }

    [Fact]
    public void PreservesTheDestinationModeOnLinux()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var path = Path.Combine(tree.Root, "state.json");
        File.WriteAllText(path, "old");
        var mode = (UnixFileMode)0x1A0;
        File.SetUnixFileMode(path, mode);

        AtomicFile.Write(path, "new"u8);

        (File.GetUnixFileMode(path) & (UnixFileMode)0x1FF).Should().Be(mode);
    }

    [Fact]
    public void Sha256IsLowerCaseHex()
    {
        AtomicFile.Sha256("hello"u8).Should()
            .Be("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824");
    }

    [Fact]
    public void DurableDirectoryFlushIsSafeForExistingMissingAndFilePathInputs()
    {
        using var tree = new TempTree();
        var directory = Path.Combine(tree.Root, "directory");
        Directory.CreateDirectory(directory);
        if (OperatingSystem.IsLinux())
            DurableFileSystem.FlushDirectory(directory).Should().BeTrue();
        else
            FluentActions.Invoking(() => DurableFileSystem.FlushDirectory(directory))
                .Should().NotThrow();

        DurableFileSystem.FlushDirectory(Path.Combine(tree.Root, "missing"))
            .Should().BeFalse();
        DurableFileSystem.FlushDirectory(null).Should().BeFalse();
        var file = Path.Combine(tree.Root, "file");
        File.WriteAllText(file, "content");
        if (OperatingSystem.IsLinux())
            DurableFileSystem.FlushDirectory(file).Should().BeFalse();
    }

    private sealed record Payload(string Name, int[] Values);
}
