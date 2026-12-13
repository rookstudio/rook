using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;

namespace Re.Kernel.Tests;

/// <summary>Invariants 3, 4 and 7 (docs/app-invariants.md 7.1): a real reconcile is SIGKILLed at an
/// arbitrary instant and the platform's own recovery must bring the world to a known state
/// without a human - every trial must converge with zero quarantine, and each retry being a new
/// process continuing the same operation proves invariant 7.</summary>
public class RecoveryHarnessTests
{
    private const int Trials = 100;
    private const int Steps = 12;
    private const int Barrier = 4;

    /// <summary>How many arbitrary interruptions one trial may take before it is given a run that
    /// is allowed to finish. The claim under test is convergence after interruption, not a race
    /// between a loaded machine's process startup and a 130 ms kill timer.</summary>
    private const int MaxKills = 40;

    private static readonly TimeSpan CompletionDeadline = TimeSpan.FromSeconds(30);

    [Fact]
    public void Inv03_04_07_EveryInterruptedRunConvergesWithoutQuarantine()
    {
        var harness = HarnessPath();
        var random = new Random(20260903); // seeded: a flake must be reproducible, not a mystery
        var totalKills = 0;
        var quarantines = 0;
        var unconverged = new List<int>();

        for (var trial = 0; trial < Trials; trial++)
        {
            var root = Path.Combine(Path.GetTempPath(), $"re-k2-trial-{trial}");
            if (Directory.Exists(root))
                TestDirectory.Delete(root);

            var kills = 0;
            while (true)
            {
                // Kill inside the run: after some barriers have committed, before others. After
                // the interruption budget, allow one run to finish: a machine whose process
                // startup exceeds every kill window would otherwise livelock the harness itself
                // rather than expose a recovery failure.
                var killAfter = kills < MaxKills
                    ? TimeSpan.FromMilliseconds(random.Next(5, 130))
                    : CompletionDeadline;
                var run = Run(harness, root, killAfter);

                if (run.Exited && run.ExitCode == 2)
                {
                    quarantines++;
                    break;
                }

                if (run.Exited)
                {
                    run.ExitCode.Should().Be(0,
                        $"a natural exit is convergence only at exit 0; stdout: {run.Stdout}; " +
                        $"stderr: {run.Stderr}");
                    break;
                }

                if (++kills > MaxKills)
                {
                    unconverged.Add(trial);
                    break;
                }
            }

            totalKills += kills;

            if (quarantines != 0)
                break;

            AssertWorldIsExactlyThePlan(root);
            TestDirectory.Delete(root);
        }

        quarantines.Should().Be(0,
            "a quarantine means the world ended up in a state none of the four recovery cases " +
            "explains — the platform would be asking a human to clean up after it");
        unconverged.Should().BeEmpty("a run that never converges is an infinite-repair loop");
        totalKills.Should().BeGreaterThan(0, "the harness must actually have been killed mid-flight");
    }

    /// <summary>The world after convergence is exactly the plan - every promised file with the
    /// promised content, no staged leftovers; "converged" is not "the process exited 0".</summary>
    private static void AssertWorldIsExactlyThePlan(string root)
    {
        var world = Path.Combine(root, "world");
        for (var i = 0; i < Steps; i++)
        {
            var path = Path.Combine(world, $"f{i:D4}.txt");
            File.Exists(path).Should().BeTrue($"step {i} promised {path}");
            Digest(File.ReadAllBytes(path)).Should()
                .Be(Digest(Encoding.UTF8.GetBytes($"content-{i}")), $"content of {path}");
        }

        Directory.GetFiles(Path.Combine(root, "staged")).Should()
            .BeEmpty("a staged form that survives recovery is garbage the platform lost track of");
    }

    private static RunResult Run(string harness, string root, TimeSpan killAfter)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(harness, $"\"{root}\" {Steps} {Barrier}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };

        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        if (process.WaitForExit(killAfter))
        {
            process.WaitForExit();
            return new RunResult(
                Exited: true,
                process.ExitCode,
                stdout.GetAwaiter().GetResult(),
                stderr.GetAwaiter().GetResult());
        }

        process.Kill(entireProcessTree: true); // SIGKILL: no cooperative shutdown, no flush, no mercy
        process.WaitForExit();
        return new RunResult(
            Exited: false,
            process.ExitCode,
            stdout.GetAwaiter().GetResult(),
            stderr.GetAwaiter().GetResult());
    }

    private sealed record RunResult(bool Exited, int ExitCode, string Stdout, string Stderr);

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes))[..16];

    private static string HarnessPath()
    {
        // The harness builds alongside the tests; walk up to the repo and across to its output.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && dir.Name != "tests")
            dir = dir.Parent;

        dir.Should().NotBeNull("the test must run from inside the repository's tests tree");

        // Mirror this assembly's own configuration and framework rather than hard-coding Debug:
        // .../tests/Re.Kernel.Tests/bin/<config>/<tfm>/ -> .../tests/Re.Kernel.CrashHarness/bin/<config>/<tfm>/
        var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var framework = here.Name;
        var configuration = here.Parent!.Name;

        var path = Path.Combine(
            dir!.FullName, "Re.Kernel.CrashHarness", "bin", configuration, framework,
            "Re.Kernel.CrashHarness" + (OperatingSystem.IsWindows() ? ".exe" : ""));

        File.Exists(path).Should().BeTrue(
            $"crash harness must be built at {path}; it is a project reference of this test project");
        return path;
    }
}
