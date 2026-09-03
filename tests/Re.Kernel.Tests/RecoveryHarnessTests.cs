using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;

namespace Re.Kernel.Tests;

/// <summary>Invariants 3, 4 and 7 (docs/architecture.md §7.1), tested the only way they can honestly
/// be tested: by killing a real reconcile with SIGKILL at an arbitrary instant and requiring the
/// platform's own recovery to bring the world to a known state without a human.
///
/// <para>The threshold is not negotiable and not sampled down: <b>every</b> trial must converge and
/// <b>no</b> trial may end in quarantine. A single quarantine here means the four recovery cases do
/// not actually cover reality, which is the difference between a platform that can be trusted with a
/// 40 GB install and one that cannot.</para>
///
/// <para>Invariant 7 comes free with the same evidence: each retry is a NEW process continuing the
/// SAME operation, so an operation demonstrably outlives the process that started it.</para></summary>
public class RecoveryHarnessTests
{
    private const int Trials = 100;
    private const int Steps = 12;
    private const int Barrier = 4;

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
                Directory.Delete(root, recursive: true);

            var kills = 0;
            while (true)
            {
                // Kill somewhere inside the run: early enough to catch a barrier mid-flight, late
                // enough that some barriers have committed.
                var killAfter = TimeSpan.FromMilliseconds(random.Next(5, 130));
                var (exited, stdout) = Run(harness, root, killAfter);

                if (stdout.Contains("QUARANTINE", StringComparison.Ordinal))
                {
                    quarantines++;
                    break;
                }

                if (exited)
                    break;

                if (++kills > 40)
                {
                    unconverged.Add(trial);
                    break;
                }
            }

            totalKills += kills;

            if (quarantines != 0)
                break;

            AssertWorldIsExactlyThePlan(root);
            Directory.Delete(root, recursive: true);
        }

        quarantines.Should().Be(0,
            "a quarantine means the world ended up in a state none of the four recovery cases " +
            "explains — the platform would be asking a human to clean up after it");
        unconverged.Should().BeEmpty("a run that never converges is an infinite-repair loop");
        totalKills.Should().BeGreaterThan(0, "the harness must actually have been killed mid-flight");
    }

    /// <summary>The world after convergence is exactly the plan: every promised file present with the
    /// promised content, and not one staged leftover. "Converged" is not "the process exited 0".</summary>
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

    private static (bool Exited, string Stdout) Run(string harness, string root, TimeSpan killAfter)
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

        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                lock (output)
                    output.AppendLine(e.Data);
        };

        process.Start();
        process.BeginOutputReadLine();

        if (process.WaitForExit(killAfter))
        {
            process.WaitForExit();
            lock (output)
                return (true, output.ToString());
        }

        process.Kill(entireProcessTree: true); // SIGKILL: no cooperative shutdown, no flush, no mercy
        process.WaitForExit();
        lock (output)
            return (false, output.ToString());
    }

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
            "Re.Kernel.CrashHarness");

        File.Exists(path).Should().BeTrue(
            $"crash harness must be built at {path}; it is a project reference of this test project");
        return path;
    }
}
