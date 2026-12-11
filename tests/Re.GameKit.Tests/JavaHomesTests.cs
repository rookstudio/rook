using FluentAssertions;
using Re.Platform;

namespace Re.GameKit.Tests;

public sealed class JavaHomesTests
{
    [Theory]
    [InlineData("1.8.0_392", 8)]
    [InlineData("21.0.1", 21)]
    [InlineData("25-ea", 25)]
    [InlineData("25", 25)]
    [InlineData("unknown", null)]
    public void ParsesJavaMajor(string text, int? expected)
    {
        JavaHomes.ParseMajor(text).Should().Be(expected);
    }

    [Fact]
    public async Task FindsExtraRootAndReadsReleaseWithoutProbe()
    {
        using var tree = new TempTree();
        var home = tree.PathOf("jdk-25");
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        await File.WriteAllTextAsync(
            Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        await File.WriteAllTextAsync(Path.Combine(home, "release"), "JAVA_VERSION=\"25.0.1\"\n");

        var probe = new Probe();
        var found = await JavaHomes.FindAsync(
            new FakeEnvironment(),
            probe,
            new JavaRequirement(21, [home]));

        found.Should().Be(new JavaHome(home, 25));
        probe.Calls.Should().Be(0);
    }

    [Fact]
    public async Task IgnoresHomeBelowMinimum()
    {
        using var tree = new TempTree();
        var home = tree.PathOf("jdk-17");
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        await File.WriteAllTextAsync(
            Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        await File.WriteAllTextAsync(Path.Combine(home, "release"), "JAVA_VERSION=\"17.0.9\"\n");

        var found = await JavaHomes.FindAsync(
            new FakeEnvironment(),
            new Probe(),
            new JavaRequirement(21, [home]));

        found.Should().BeNull();
    }

    private sealed class FakeEnvironment : IPlatformEnvironment
    {
        public string? GetEnvironmentVariable(string name) => null;
        public string GetFolderPath(Environment.SpecialFolder folder) => string.Empty;
        public string ExpandEnvironmentVariables(string value) => value;
        public string UserName => "test";
        public bool IsWindows => false;
        public bool IsLinux => false;
    }

    private sealed class Probe : IJavaRuntimeProbe
    {
        public int Calls { get; private set; }

        public Task<JavaRuntimeInfo> InspectAsync(
            string executable,
            int minimumMajor,
            CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new JavaRuntimeInfo(executable, true, true, 25, "Java 25"));
        }
    }
}
