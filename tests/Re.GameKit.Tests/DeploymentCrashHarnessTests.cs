using System.Diagnostics;
using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

[Collection("deployment-crash")]
public sealed class DeploymentCrashHarnessTests
{
    private static readonly TimeSpan ReadyDeadline = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData("fresh", "link-before-done", 0, "rolled-back")]
    [InlineData("fresh", "effects-before-record", -1, "rolled-back")]
    [InlineData("fresh", "record-before-close", -1, "committed")]
    [InlineData("fresh", "close-before-delete", -1, "committed")]
    [InlineData("same-revision", "link-before-done", 1, "rolled-back")]
    [InlineData("purge", "purge-record-before-close", -1, "rolled-back")]
    [InlineData("purge", "purge-close-before-delete", -1, "committed")]
    [InlineData("purge-restored-backup", "purge-record-before-close", -1, "rolled-back")]
    public async Task AKilledDeploymentRecoversToADefinedState(
        string scenario,
        string crashAt,
        int crashIndex,
        string expectedOutcome)
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-deploy-crash-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var ready = Path.Combine(root, "ready");
            var process = Start(root, scenario, crashAt, crashIndex, ready);
            try
            {
                await WaitForReadyAsync(process, ready);
                process.HasExited.Should().BeFalse($"the harness must block at {crashAt}");
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(new CancellationTokenSource(
                    TimeSpan.FromSeconds(10)).Token);
                process.HasExited.Should().BeTrue();
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }

            var engine = new ContentDeploymentEngine(
                Path.Combine(root, "state"),
                new ContentDeploymentLayout(
                    [new ContentRoot("game", Path.Combine(root, "game"))],
                    [],
                    DefaultMethod: ContentDeploymentMethods.Copy));
            var recovery = await engine.RecoverAsync("instance");
            recovery.Outcome.Should().Be(expectedOutcome);

            var target = Path.Combine(root, "game", "file-0.bin");
            var journal = Path.Combine(root, "state", "deployment.journal.jsonl");
            File.Exists(journal).Should().BeFalse();
            switch (expectedOutcome)
            {
                case "rolled-back":
                    if (scenario == "same-revision")
                        File.ReadAllText(target).Should().Be("user edit");
                    else if (scenario == "purge")
                        File.ReadAllText(target).Should().Be("v1-0");
                    else if (scenario == "purge-restored-backup")
                        File.ReadAllText(target).Should().Be("v2-0");
                    else
                        File.Exists(target).Should().BeFalse();
                    break;
                case "committed":
                    File.Exists(target).Should().Be(scenario != "purge");
                    break;
            }
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static Process Start(
        string root, string scenario, string crashAt, int crashIndex, string ready)
    {
        var start = new ProcessStartInfo(HarnessPath())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[]
                 {
                     "--root", root, "--ops", "2", "--scenario", scenario,
                     "--crash-at", crashAt, "--ready", ready,
                 })
        {
            start.ArgumentList.Add(argument);
        }
        if (crashIndex >= 0)
        {
            start.ArgumentList.Add("--crash-index");
            start.ArgumentList.Add(crashIndex.ToString());
        }
        return Process.Start(start)
            ?? throw new InvalidOperationException("The crash harness did not start.");
    }

    private static async Task WaitForReadyAsync(Process process, string ready)
    {
        var deadline = DateTime.UtcNow + ReadyDeadline;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(ready))
                return;
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    $"The crash harness exited before '{Path.GetFileName(ready)}' was written: "
                    + process.StandardError.ReadToEnd());
            }
            await Task.Delay(20);
        }
        throw new TimeoutException("The crash harness did not reach its armed crash point.");
    }

    private static string HarnessPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && dir.Name != "tests")
            dir = dir.Parent;
        dir.Should().NotBeNull("the test runs from inside the repository's tests tree");
        var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var path = Path.Combine(
            dir!.FullName, "Re.GameKit.CrashHarness", "bin", here.Parent!.Name, here.Name,
            "Re.GameKit.CrashHarness" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        File.Exists(path).Should().BeTrue($"crash harness must be built at {path}");
        return path;
    }
}
