using FluentAssertions;

namespace Re.Platform.Local.Tests;

public sealed class PlatformServicesTests
{
    [Fact]
    public void EnvironmentAdapterMatchesTheHost()
    {
        var environment = new SystemPlatformEnvironment();

        environment.IsWindows.Should().Be(OperatingSystem.IsWindows());
        environment.IsLinux.Should().Be(OperatingSystem.IsLinux());
        environment.UserName.Should().Be(Environment.UserName);
        environment.GetEnvironmentVariable("PATH")
            .Should().Be(Environment.GetEnvironmentVariable("PATH"));
    }

    [Fact]
    public void ProcessQueryFindsTheCurrentProcessAndReusesTheSnapshot()
    {
        var query = new SystemProcessQuery();
        var name = System.Diagnostics.Process.GetCurrentProcess().ProcessName;

        var first = query.Find(name);
        var second = query.Find(name);

        first.Running.Should().BeTrue();
        first.ProcessIds.Should().Contain(Environment.ProcessId);
        second.Should().Be(first);
    }

    [Fact]
    public void ProcessQueryReportsAnAbsentProcess()
    {
        var query = new SystemProcessQuery();

        var result = query.Find($"re-absent-{Guid.NewGuid():N}");

        result.Running.Should().BeFalse();
        result.ProcessIds.Should().BeEmpty();
    }

    [Fact]
    public async Task ModernJavaVersionIsParsedAndCompared()
    {
        var executable = TempExecutable();
        try
        {
            var probe = Fake(output:
                "openjdk version \"21.0.5\" 2024-10-15\nOpenJDK Runtime Environment");

            var info = await probe.InspectAsync(executable, 17);

            info.Exists.Should().BeTrue();
            info.Compatible.Should().BeTrue();
            info.Major.Should().Be(21);
            info.Detail.Should().Be("Java 21");
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public async Task LegacyJavaOneDotEightMapsToMajorEight()
    {
        var executable = TempExecutable();
        try
        {
            var probe = Fake(output:
                "java version \"1.8.0_442\"\nJava(TM) SE Runtime Environment");

            var info = await probe.InspectAsync(executable, 17);

            info.Exists.Should().BeTrue();
            info.Compatible.Should().BeFalse();
            info.Major.Should().Be(8);
            info.Detail.Should().Contain("older than the required Java 17");
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public async Task MissingExecutableIsReportedWithoutStartingAProcess()
    {
        var probe = new JavaVersionProbe(
            TimeSpan.FromSeconds(1),
            (_, _) => throw new InvalidOperationException("A missing executable must not be run."));

        var info = await probe.InspectAsync(
            Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}"),
            17);

        info.Exists.Should().BeFalse();
        info.Compatible.Should().BeFalse();
        info.Major.Should().BeNull();
        info.Detail.Should().Contain("not found");
    }

    [Fact]
    public async Task UnparseableOutputIsNotCompatible()
    {
        var executable = TempExecutable();
        try
        {
            var probe = Fake(output: "the runtime printed no version banner");

            var info = await probe.InspectAsync(executable, 17);

            info.Exists.Should().BeTrue();
            info.Compatible.Should().BeFalse();
            info.Major.Should().BeNull();
            info.Detail.Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public async Task RunnerFailureIsReportedAsAnExistingButUnusableRuntime()
    {
        var executable = TempExecutable();
        try
        {
            var probe = Fake(failure: "Java did not answer within the probe timeout.");

            var info = await probe.InspectAsync(executable, 17);

            info.Exists.Should().BeTrue();
            info.Compatible.Should().BeFalse();
            info.Major.Should().BeNull();
            info.Detail.Should().Be("Java did not answer within the probe timeout.");
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public async Task EmptyOutputIsReportedWithoutAVersion()
    {
        var executable = TempExecutable();
        try
        {
            var info = await Fake(output: " ").InspectAsync(executable, 17);

            info.Exists.Should().BeTrue();
            info.Compatible.Should().BeFalse();
            info.Major.Should().BeNull();
            info.Detail.Should().Contain("without reporting a version");
        }
        finally
        {
            File.Delete(executable);
        }
    }

    private static JavaVersionProbe Fake(string? output = null, string? failure = null) =>
        new(
            TimeSpan.FromSeconds(1),
            (_, _) => Task.FromResult(new JavaProbeResult(output, failure)));

    private static string TempExecutable()
    {
        var path = Path.Combine(Path.GetTempPath(), $"re-java-probe-{Guid.NewGuid():N}");
        File.WriteAllBytes(path, []);
        return path;
    }
}
