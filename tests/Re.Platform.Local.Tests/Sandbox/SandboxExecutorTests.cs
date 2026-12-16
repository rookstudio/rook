using System.Collections.Immutable;
using System.Diagnostics;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class SandboxExecutorTests
{
    private static readonly SandboxProfile Profile = SandboxProfiles.LinuxX64ManagedV1;

    [Fact]
    public async Task MissingHelperRefusesUnavailableAndNeverStartsTarget()
    {
        using var fixture = new SandboxFixture();
        var plan = Plan(fixture);
        var locator = new SandboxHelperLocator(Path.Combine(fixture.Root, "no-release"));
        var executor = new SandboxExecutor(locator);

        var result = await executor.ExecuteAsync(plan, fixture.Request());

        Assert.Equal(SandboxExecutionStatus.Refused, result.Status);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.HelperMissing &&
            refusal.Code == SandboxRefusals.Unavailable);
        Assert.False(File.Exists(fixture.TargetMarker));
    }

    [Fact]
    public async Task PlanRefusalPropagatesWithoutLookingForOrStartingHelper()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot() with
        {
            Landlock = new LandlockSnapshot(null, 38),
        };
        var planResult = LinuxSandboxPlanner.Plan(Profile, fixture.Request(), snapshot);
        Assert.False(planResult.IsAllowed);
        var started = Path.Combine(fixture.Root, "helper-started");
        fixture.WriteHelper($"printf x > '{started}'\nexit 23\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));

        var result = await executor.ExecuteAsync(planResult, fixture.Request());

        Assert.Equal(SandboxExecutionStatus.Refused, result.Status);
        Assert.Single(result.Refusals);
        Assert.Equal(SandboxRefusalReason.LandlockUnavailable, result.Refusals[0].Reason);
        Assert.Equal(SandboxRefusals.Unavailable, result.Refusals[0].Code);
        Assert.False(File.Exists(started));
        Assert.False(File.Exists(fixture.TargetMarker));
    }

    [Fact]
    public async Task InvalidPlansAndMismatchedRequestsProduceTypedRefusals()
    {
        using var fixture = new SandboxFixture();
        var plan = Plan(fixture);
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));

        var nullPlan = await executor.ExecuteAsync((SandboxLaunchPlan?)null, fixture.Request());
        Assert.Equal(SandboxExecutionStatus.Refused, nullPlan.Status);
        Assert.Contains(nullPlan.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanUnavailable &&
            refusal.Code == SandboxRefusals.Unavailable);

        var nullRequest = await executor.ExecuteAsync(plan, null);
        Assert.Contains(nullRequest.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid &&
            refusal.Code == SandboxRefusals.PlanInvalid);

        var changedEnvironment = fixture.Request(
            environment: fixture.EnvironmentWith((DotnetDiagnosticsEnvironment.LangName, "en_US")));
        var mismatch = await executor.ExecuteAsync(plan, changedEnvironment);
        Assert.Contains(mismatch.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.EnvironmentNotMinimal &&
            refusal.Code == SandboxRefusals.PlanEnvironment);
        Assert.False(File.Exists(fixture.TargetMarker));
    }

    [Fact]
    public async Task HelperProcessLifecycleIsBoundedAndNotAConfinementSuccessClaim()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        var started = Path.Combine(fixture.Root, "helper-started");
        fixture.WriteHelper($"printf x > '{started}'\nprintf out\nprintf err >&2\nexit 23\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));

        var result = await executor.ExecuteAsync(Plan(fixture), fixture.Request());

        Assert.Equal(SandboxExecutionStatus.Exited, result.Status);
        Assert.Equal(23, result.ExitCode);
        Assert.Equal("out", result.Stdout);
        Assert.Equal("err", result.Stderr);
        Assert.False(result.StdoutTruncated);
        Assert.False(result.StderrTruncated);
        Assert.Empty(result.Refusals);
        Assert.False(result.IsSuccess);
        Assert.True(File.Exists(started));
        Assert.False(File.Exists(fixture.TargetMarker));
    }

    [Fact]
    public async Task HelperRefusalLineIsPropagatedTyped()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        fixture.WriteHelper(
            "printf 'rook-sandbox-refusal sandbox.unavailable landlock_abi_unsupported observed ABI 3\\n' >&2\n" +
            "exit 125\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));

        var result = await executor.ExecuteAsync(Plan(fixture), fixture.Request());

        Assert.Equal(SandboxExecutionStatus.Refused, result.Status);
        Assert.False(result.IsSuccess);
        Assert.Equal(string.Empty, result.Stdout);
        var refusal = Assert.Single(result.Refusals);
        Assert.Equal(SandboxRefusalReason.LandlockAbiUnsupported, refusal.Reason);
        Assert.Equal(SandboxRefusals.Unavailable, refusal.Code);
        Assert.Equal("observed ABI 3", refusal.Detail);
        Assert.False(File.Exists(fixture.TargetMarker));
    }

    [Fact]
    public async Task MalformedHelperRefusalIsStillTypedUnavailable()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        fixture.WriteHelper("printf 'not a refusal\\n' >&2\nexit 125\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));

        var result = await executor.ExecuteAsync(Plan(fixture), fixture.Request());

        Assert.Equal(SandboxExecutionStatus.Refused, result.Status);
        var refusal = Assert.Single(result.Refusals);
        Assert.Equal(SandboxRefusalReason.HelperProtocolInvalid, refusal.Reason);
        Assert.Equal(SandboxRefusals.Unavailable, refusal.Code);
    }

    [Fact]
    public async Task OutputIsCappedPerStreamAtThePlanLimit()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        var profile = Profile with
        {
            Limits = Profile.Limits with { OutputBytes = 16 },
        };
        var plan = Plan(fixture, profile);
        var noise = new string('A', 64);
        var errorNoise = new string('B', 64);
        fixture.WriteHelper($"printf '{noise}'\nprintf '{errorNoise}' >&2\nexit 23\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));

        var result = await executor.ExecuteAsync(plan, fixture.Request());

        Assert.Equal(SandboxExecutionStatus.Exited, result.Status);
        Assert.Equal(16, result.Stdout.Length);
        Assert.Equal(16, result.Stderr.Length);
        Assert.All(result.Stdout, character => Assert.Equal('A', character));
        Assert.All(result.Stderr, character => Assert.Equal('B', character));
        Assert.True(result.StdoutTruncated);
        Assert.True(result.StderrTruncated);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task TimeoutKillsAndReapsWorkerAndHelperProcessTree()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        var childPidFile = Path.Combine(fixture.Root, "child.pid");
        var profile = Profile with
        {
            Limits = Profile.Limits with { WallTime = TimeSpan.FromSeconds(1) },
        };
        var plan = Plan(fixture, profile);
        fixture.WriteHelper(
            $"sleep 30 & echo $! > '{childPidFile}'\nwait\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));

        var result = await executor.ExecuteAsync(plan, fixture.Request());

        Assert.Equal(SandboxExecutionStatus.TimedOut, result.Status);
        Assert.Null(result.ExitCode);
        Assert.False(result.IsSuccess);
        Assert.Empty(result.Refusals);
        Assert.False(File.Exists(fixture.TargetMarker));
        Assert.True(File.Exists(childPidFile));
        var childPid = int.Parse(File.ReadAllText(childPidFile).Trim());
        Assert.True(WaitForProcessExit(childPid));
    }

    [Fact]
    public async Task CancellationKillsTreeAndPreCancelledTokenNeverStartsHelper()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var fixture = new SandboxFixture();
        var preCancelledMarker = Path.Combine(fixture.Root, "pre-cancelled-started");
        fixture.WriteHelper($"printf x > '{preCancelledMarker}'\n");
        var executor = new SandboxExecutor(new SandboxHelperLocator(fixture.HelperReleaseRoot));
        using (var already = new CancellationTokenSource())
        {
            already.Cancel();
            var cancelled = await executor.ExecuteAsync(
                Plan(fixture),
                fixture.Request(),
                already.Token);
            Assert.Equal(SandboxExecutionStatus.Cancelled, cancelled.Status);
            Assert.False(cancelled.IsSuccess);
            Assert.False(File.Exists(preCancelledMarker));
        }

        using var fixture2 = new SandboxFixture();
        var pidFile = Path.Combine(fixture2.Root, "cancel.pid");
        fixture2.WriteHelper($"sleep 30 & echo $! > '{pidFile}'\nwait\n");
        var executor2 = new SandboxExecutor(new SandboxHelperLocator(fixture2.HelperReleaseRoot));
        using var cts = new CancellationTokenSource();
        var task = executor2.ExecuteAsync(Plan(fixture2), fixture2.Request(), cts.Token);
        Assert.True(WaitForFile(pidFile, TimeSpan.FromSeconds(5)));
        cts.Cancel();
        var result = await task;
        Assert.Equal(SandboxExecutionStatus.Cancelled, result.Status);
        Assert.Null(result.ExitCode);
        Assert.Empty(result.Refusals);
        Assert.False(File.Exists(fixture2.TargetMarker));
        Assert.True(WaitForProcessExit(int.Parse(File.ReadAllText(pidFile).Trim())));
    }

    private static SandboxLaunchPlan Plan(
        SandboxFixture fixture,
        SandboxProfile? profile = null)
    {
        var result = LinuxSandboxPlanner.Plan(
            profile ?? Profile,
            fixture.Request(),
            SandboxTestSupport.AvailableSnapshot());
        Assert.True(result.IsAllowed, "fixture plan must validate");
        return Assert.IsType<SandboxLaunchPlan>(result.Plan);
    }

    private static bool WaitForFile(string path, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0)
                return true;
            Thread.Sleep(10);
        }

        return false;
    }

    private static bool WaitForProcessExit(int pid)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(3))
        {
            var statusPath = $"/proc/{pid}/status";
            if (!File.Exists(statusPath))
                return true;
            try
            {
                var status = File.ReadAllText(statusPath);
                var stateLine = status.Split('\n')
                    .FirstOrDefault(line => line.StartsWith("State:", StringComparison.Ordinal));
                if (stateLine is not null && stateLine.Contains('Z'))
                    return true;
            }
            catch (IOException)
            {
                return true;
            }

            Thread.Sleep(10);
        }

        return false;
    }
}
