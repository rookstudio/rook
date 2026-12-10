using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class FileBaselineTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-baseline-" + Guid.NewGuid().ToString("N"));

    public FileBaselineTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // Best effort: the fixture is disposable state, not evidence.
        }
    }

    [Fact]
    public async Task ARecordedTreeComparesClean()
    {
        Write("Client/Game.exe", 4096);
        Write("Client/Assets/a.bin", 128);

        var baseline = await FileBaseline.RecordAsync(_root);
        var comparison = await FileBaseline.CompareAsync(_root, baseline);

        baseline.Should().HaveCount(2);
        baseline.Should().OnlyContain(file => file.Hashed && file.Sha256!.Length == 64);
        comparison.Complete.Should().BeTrue();
        comparison.Checked.Should().Be(2);
    }

    [Fact]
    public async Task AMissingFileIsReportedAndCounted()
    {
        Write("Client/Game.exe", 4096);
        Write("Client/Assets/a.bin", 128);
        var baseline = await FileBaseline.RecordAsync(_root);
        File.Delete(Path.Combine(_root, "Client", "Assets", "a.bin"));

        var comparison = await FileBaseline.CompareAsync(_root, baseline);

        comparison.Complete.Should().BeFalse();
        comparison.Missing.Should().Be(1);
        comparison.Findings.Should().ContainSingle()
            .Which.Path.Should().Be("Client/Assets/a.bin");
    }

    [Fact]
    public async Task AChangedSizeIsAMismatchNotAMissingFile()
    {
        var path = Write("Client/Game.exe", 4096);
        var baseline = await FileBaseline.RecordAsync(_root);
        await File.WriteAllBytesAsync(path, new byte[2048]);

        var comparison = await FileBaseline.CompareAsync(_root, baseline);

        comparison.Findings.Should().ContainSingle()
            .Which.Kind.Should().Be("mismatch");
        comparison.Missing.Should().Be(0);
    }

    [Fact]
    public async Task SameSizeDifferentBytesFailsTheRecordedDigest()
    {
        var path = Write("Client/Game.exe", 4096);
        var baseline = await FileBaseline.RecordAsync(_root);
        var bytes = new byte[4096];
        bytes[0] = 0x7f;
        await File.WriteAllBytesAsync(path, bytes);

        var comparison = await FileBaseline.CompareAsync(_root, baseline);

        comparison.Findings.Should().ContainSingle()
            .Which.Message.Should().Contain("SHA-256");
    }

    [Fact]
    public async Task ABigFileKeepsItsSizeWithoutADigest()
    {
        Write("Client/Assets/big.bin", 4096);
        var baseline = await FileBaseline.RecordAsync(
            _root,
            new BaselineOptions { MaxHashedFileBytes = 1024 });

        var file = baseline.Should().ContainSingle().Subject;
        file.Bytes.Should().Be(4096);
        file.Hashed.Should().BeFalse();
        file.Sha256.Should().BeNull();
    }

    [Fact]
    public async Task AnUnsafeRecordedPathIsRefusedInsteadOfFollowingIt()
    {
        Write("Client/Game.exe", 16);
        var baseline = new[] { new BaselineFile("../escape.exe", 10, null, false) };

        var comparison = await FileBaseline.CompareAsync(_root, baseline);

        comparison.Complete.Should().BeFalse();
        comparison.Findings.Should().ContainSingle()
            .Which.Kind.Should().Be("unreadable");
    }

    private string Write(string relative, int bytes)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }
}
