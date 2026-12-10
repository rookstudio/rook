using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class InstallProbeTests : IDisposable
{
    private static readonly InstallProbeLayout Layout = new(
        "Game.exe",
        MinimumExecutableBytes: 1024,
        Directories: ["Game_Data"],
        Files: ["config.ini"]);

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-install-probe-" + Guid.NewGuid().ToString("N"));

    public InstallProbeTests() => Directory.CreateDirectory(_root);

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
    public void ACompleteTreeIsUsable()
    {
        Game(_root);

        var result = InstallProbe.Inspect(_root, Layout);

        result.Usable.Should().BeTrue();
        result.Root.Should().Be(Path.TrimEndingDirectorySeparator(Path.GetFullPath(_root)));
        result.Findings.Should().BeEmpty();
    }

    [Fact]
    public void AStubExecutableIsReportedAsTooSmall()
    {
        Game(_root, executableBytes: 10);

        var result = InstallProbe.Inspect(_root, Layout);

        result.Usable.Should().BeFalse();
        result.Findings.Should().ContainSingle()
            .Which.Kind.Should().Be("executable-too-small");
    }

    [Fact]
    public void MissingFoldersAndFilesAreNamed()
    {
        File.WriteAllBytes(Path.Combine(_root, "Game.exe"), new byte[2048]);

        var result = InstallProbe.Inspect(_root, Layout);

        result.Usable.Should().BeFalse();
        result.Findings.Select(finding => finding.Kind)
            .Should().BeEquivalentTo("missing-directory", "missing-file");
    }

    [Fact]
    public void AMissingRootIsNotAnException()
    {
        var result = InstallProbe.Inspect(Path.Combine(_root, "absent"), Layout);

        result.Usable.Should().BeFalse();
        result.Findings.Should().ContainSingle().Which.Kind.Should().Be("missing-root");
    }

    [Fact]
    public void FindToleratesOneWrapperDirectory()
    {
        var nested = Path.Combine(_root, "Games");
        Directory.CreateDirectory(nested);
        Game(nested);

        var result = InstallProbe.Find(_root, Layout);

        result.Usable.Should().BeTrue();
        result.Root.Should().Be(Path.TrimEndingDirectorySeparator(Path.GetFullPath(nested)));
    }

    [Fact]
    public void FindPrefersTheCandidateItself()
    {
        Game(_root);
        var nested = Path.Combine(_root, "Games");
        Directory.CreateDirectory(nested);
        Game(nested);

        var result = InstallProbe.Find(_root, Layout);

        result.Root.Should().Be(Path.TrimEndingDirectorySeparator(Path.GetFullPath(_root)));
    }

    private static void Game(string root, int executableBytes = 4096)
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "Game.exe"), new byte[executableBytes]);
        Directory.CreateDirectory(Path.Combine(root, "Game_Data"));
        File.WriteAllText(Path.Combine(root, "config.ini"), "[General]\nversion=1\n");
    }
}
