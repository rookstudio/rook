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
            TestDirectory.Delete(_root);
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

    [Fact]
    public void LinkedExecutableDirectoryAndWrapperAreRefused()
    {
        if (OperatingSystem.IsWindows())
            return;
        Game(_root, executableBytes: 4096);
        var executable = Path.Combine(_root, "Game.exe");
        var realExecutable = Path.Combine(_root, "real-executable");
        File.Move(executable, realExecutable);
        File.CreateSymbolicLink(executable, realExecutable);
        var linkedExecutable = InstallProbe.Inspect(_root, Layout);
        linkedExecutable.Usable.Should().BeFalse();
        linkedExecutable.Findings.Should().Contain(finding =>
            finding.Kind == "reparse-point" && finding.Path == "Game.exe");
        File.Delete(executable);

        File.Move(realExecutable, executable);
        var data = Path.Combine(_root, "Game_Data");
        Directory.Delete(data, recursive: true);
        var realData = Path.Combine(_root, "real-data");
        Directory.CreateDirectory(realData);
        Directory.CreateSymbolicLink(data, realData);
        var linkedDirectory = InstallProbe.Inspect(_root, Layout);
        linkedDirectory.Usable.Should().BeFalse();
        linkedDirectory.Findings.Should().Contain(finding =>
            finding.Kind == "reparse-point" && finding.Path == "Game_Data");

        Directory.Delete(data);
        var wrapper = Path.Combine(_root, "Games");
        Directory.CreateDirectory(wrapper);
        var realNested = Path.Combine(_root, "real-nested");
        Directory.CreateDirectory(realNested);
        Game(realNested);
        var linkedWrapper = Path.Combine(wrapper, "linked");
        Directory.CreateSymbolicLink(linkedWrapper, realNested);
        InstallProbe.Find(wrapper, Layout).Usable.Should().BeFalse();
    }

    [Fact]
    public void LinkedRootIsRefused()
    {
        if (OperatingSystem.IsWindows())
            return;
        var real = Path.Combine(_root, "real");
        Directory.CreateDirectory(real);
        Game(real);
        var link = Path.Combine(_root, "linked-root");
        Directory.CreateSymbolicLink(link, real);

        var result = InstallProbe.Inspect(link, Layout);

        result.Usable.Should().BeFalse();
        result.Findings.Should().ContainSingle()
            .Which.Kind.Should().Be("reparse-point");
    }

    private static void Game(string root, int executableBytes = 4096)
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "Game.exe"), new byte[executableBytes]);
        Directory.CreateDirectory(Path.Combine(root, "Game_Data"));
        File.WriteAllText(Path.Combine(root, "config.ini"), "[General]\nversion=1\n");
    }
}
