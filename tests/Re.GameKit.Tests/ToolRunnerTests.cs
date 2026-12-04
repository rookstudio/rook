using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class ToolRunnerTests
{
    [Fact]
    public async Task CapturesExitAndBothStreams()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        var runner = new ToolRunner();
        var result = await runner.RunAsync(new ToolRequest(
            "/bin/sh",
            ["-c", "printf out; printf err >&2; exit 3"]));

        result.ExitCode.Should().Be(3);
        result.StandardOutput.Should().Be("out");
        result.StandardError.Should().Be("err");
        result.TimedOut.Should().BeFalse();
    }

    [Fact]
    public async Task KillsOnTimeoutAndReportsIt()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        var runner = new ToolRunner();
        var result = await runner.RunAsync(new ToolRequest(
            "/bin/sh",
            ["-c", "sleep 30"],
            Timeout: TimeSpan.FromMilliseconds(100)));

        result.TimedOut.Should().BeTrue();
    }
}
