using System.Collections.Immutable;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class SandboxPlannerTests
{
    private static readonly SandboxProfile Profile = SandboxProfiles.LinuxX64ManagedV1;

    [Fact]
    public void ValidRequestProducesDeterministicPlanShape()
    {
        using var fixture = new SandboxFixture();
        var request = fixture.Request(
            roots: ImmutableArray.Create(fixture.PackageRoot, fixture.RuntimeRoot));
        var snapshot = SandboxTestSupport.AvailableSnapshot();

        var result = LinuxSandboxPlanner.Plan(Profile, request, snapshot);

        Assert.True(result.IsAllowed);
        Assert.Empty(result.Refusals);
        var plan = Assert.IsType<SandboxLaunchPlan>(result.Plan);
        Assert.Same(Profile, plan.Profile);
        Assert.Same(Profile.Limits, plan.Limits);
        Assert.Equal(fixture.Executable, plan.Executable);
        Assert.Equal(fixture.RuntimeRoot, plan.PrivateRuntimeRoot);
        var expectedRoots = new[] { fixture.PackageRoot, fixture.RuntimeRoot }
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedRoots, plan.ReadOnlyRoots.ToArray());
        Assert.Empty(plan.WritableRoots);
        Assert.Equal(5, plan.Environment.Count);
        Assert.Equal(
            "0",
            plan.Environment[DotnetDiagnosticsEnvironment.EnableDiagnosticsName]);
        Assert.Equal(
            fixture.RuntimeRoot,
            plan.Environment[DotnetDiagnosticsEnvironment.RootName]);
        Assert.Equal(snapshot, plan.Probe.Snapshot);
        Assert.True(plan.Probe.IsAvailable);
    }

    [Fact]
    public void CustomLimitsAreCarriedInThePlan()
    {
        using var fixture = new SandboxFixture();
        var customLimits = Profile.Limits with
        {
            MemoryBytes = 64L * 1024 * 1024,
            Pids = 16,
            WallTime = TimeSpan.FromSeconds(5),
        };
        var profile = Profile with { Limits = customLimits };

        var result = LinuxSandboxPlanner.Plan(
            profile,
            fixture.Request(),
            SandboxTestSupport.AvailableSnapshot());

        Assert.True(result.IsAllowed);
        var plan = Assert.IsType<SandboxLaunchPlan>(result.Plan);
        Assert.Equal(customLimits, plan.Limits);
        Assert.Equal(64L * 1024 * 1024, plan.Limits.MemoryBytes);
        Assert.Equal(16, plan.Limits.Pids);
    }

    [Fact]
    public void ProfileValidationRejectsIdentityLimitsAndControllers()
    {
        var nullRefusals = SandboxProfileValidator.Validate(null);
        Assert.Contains(nullRefusals, refusal =>
            refusal.Reason == SandboxRefusalReason.ProfileUnsupported &&
            refusal.Code == SandboxRefusals.ProfileInvalid);
        Assert.Empty(SandboxProfileValidator.Validate(Profile));

        var wrongId = Profile with { Id = "other-profile" };
        Assert.Contains(SandboxProfileValidator.Validate(wrongId), refusal =>
            refusal.Reason == SandboxRefusalReason.ProfileUnsupported);
        var wrongVersion = Profile with { Version = 2 };
        Assert.Contains(SandboxProfileValidator.Validate(wrongVersion), refusal =>
            refusal.Reason == SandboxRefusalReason.ProfileUnsupported);
        var badLandlock = Profile with { MinimumLandlockAbi = 0 };
        Assert.Contains(SandboxProfileValidator.Validate(badLandlock), refusal =>
            refusal.Reason == SandboxRefusalReason.ProfileUnsupported);

        SandboxLimits[] invalidLimits =
        [
            Profile.Limits with { MemoryBytes = 0 },
            Profile.Limits with { MemoryBytes = long.MaxValue },
            Profile.Limits with { SwapBytes = -1 },
            Profile.Limits with { CpuMillicores = 0 },
            Profile.Limits with { Pids = 0 },
            Profile.Limits with { ScratchBytes = 0 },
            Profile.Limits with { FileDescriptors = 0 },
            Profile.Limits with { OutputBytes = 0 },
            Profile.Limits with { WallTime = TimeSpan.Zero },
            Profile.Limits with { WallTime = TimeSpan.FromDays(2) },
        ];
        foreach (var limits in invalidLimits)
        {
            var refusals = SandboxProfileValidator.Validate(Profile with { Limits = limits });
            Assert.Contains(refusals, refusal =>
                refusal.Reason == SandboxRefusalReason.ProfileLimitsInvalid &&
                refusal.Code == SandboxRefusals.ProfileInvalid);
        }

        SandboxProfile[] invalidControllers =
        [
            Profile with { RequiredCgroupControllers = ImmutableArray<string>.Empty },
            Profile with { RequiredCgroupControllers = ImmutableArray.Create("cpu", "cpu") },
            Profile with { RequiredCgroupControllers = ImmutableArray.Create("CPU") },
            Profile with { RequiredCgroupControllers = ImmutableArray.Create("cpu", "bad-name") },
        ];
        foreach (var profile in invalidControllers)
        {
            Assert.Contains(SandboxProfileValidator.Validate(profile), refusal =>
                refusal.Reason == SandboxRefusalReason.ProfileUnsupported);
        }
    }

    [Fact]
    public void InvalidExecutableIsRefusedWithoutPlan()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();
        var missing = Path.Combine(fixture.RuntimeRoot, "missing");
        var directory = Path.Combine(fixture.RuntimeRoot, "directory");
        Directory.CreateDirectory(directory);
        var nonExecutable = Path.Combine(fixture.RuntimeRoot, "data");
        File.WriteAllText(nonExecutable, "data");
        var link = Path.Combine(fixture.RuntimeRoot, "link");
        File.CreateSymbolicLink(link, fixture.Executable);
        var outside = Path.Combine(fixture.PackageRoot, "outside");
        File.WriteAllText(outside, "#!/bin/sh\n");
        SandboxFixture.MakeExecutable(outside);

        SandboxLaunchRequest[] requests =
        [
            fixture.Request(executable: missing),
            fixture.Request(executable: directory),
            fixture.Request(executable: "runtime/worker"),
            fixture.Request(executable: nonExecutable),
            fixture.Request(executable: link),
            fixture.Request(executable: outside),
        ];
        foreach (var request in requests)
        {
            var result = LinuxSandboxPlanner.Plan(Profile, request, snapshot);
            Assert.False(result.IsAllowed);
            Assert.Null(result.Plan);
            Assert.Contains(result.Refusals, refusal =>
                refusal.Reason == SandboxRefusalReason.ExecutableInvalid &&
                refusal.Code == SandboxRefusals.PlanExecutable);
        }
    }

    [Fact]
    public void InvalidRootsAndUncoveredRuntimeAreRefused()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();
        var missingRoot = Path.Combine(fixture.Root, "missing");
        var symlinkRoot = Path.Combine(fixture.Root, "linked-runtime");
        Directory.CreateSymbolicLink(symlinkRoot, fixture.RuntimeRoot);

        (SandboxLaunchRequest Request, SandboxRefusalReason Reason)[] cases =
        [
            (fixture.Request(roots: ImmutableArray<string>.Empty),
                SandboxRefusalReason.ReadOnlyRootInvalid),
            (fixture.Request(roots: ImmutableArray.Create(fixture.RuntimeRoot, "package")),
                SandboxRefusalReason.ReadOnlyRootInvalid),
            (fixture.Request(roots: ImmutableArray.Create(fixture.RuntimeRoot, missingRoot)),
                SandboxRefusalReason.ReadOnlyRootInvalid),
            (fixture.Request(roots: ImmutableArray.Create("/")),
                SandboxRefusalReason.ReadOnlyRootInvalid),
            (fixture.Request(roots: ImmutableArray.Create("/proc")),
                SandboxRefusalReason.ReadOnlyRootInvalid),
            (fixture.Request(roots: ImmutableArray.Create("/proc/self")),
                SandboxRefusalReason.ReadOnlyRootInvalid),
            (fixture.Request(roots: ImmutableArray.Create("/sys/fs/cgroup")),
                SandboxRefusalReason.ReadOnlyRootInvalid),
            (fixture.Request(roots: ImmutableArray.Create("/dev/shm")),
                SandboxRefusalReason.ReadOnlyRootInvalid),
            (fixture.Request(roots: ImmutableArray.Create("/run/user/1000")),
                SandboxRefusalReason.ReadOnlyRootInvalid),
            (fixture.Request(roots: ImmutableArray.Create(fixture.RuntimeRoot, symlinkRoot)),
                SandboxRefusalReason.ReadOnlyRootInvalid),
            (fixture.Request(roots: ImmutableArray.Create(
                    fixture.RuntimeRoot,
                    fixture.RuntimeRoot + "/.")),
                SandboxRefusalReason.ReadOnlyRootInvalid),
            (fixture.Request(roots: ImmutableArray.Create(fixture.PackageRoot)),
                SandboxRefusalReason.PrivateRuntimeInvalid),
            (fixture.Request(runtimeRoot: "/proc"),
                SandboxRefusalReason.PrivateRuntimeInvalid),
            (fixture.Request(runtimeRoot: "/proc/self/runtime"),
                SandboxRefusalReason.PrivateRuntimeInvalid),
            (fixture.Request(
                    runtimeRoot: "/sys/fs/cgroup/runtime",
                    roots: ImmutableArray.Create("/sys/fs/cgroup")),
                SandboxRefusalReason.PrivateRuntimeInvalid),
        ];
        foreach (var (request, reason) in cases)
        {
            var result = LinuxSandboxPlanner.Plan(Profile, request, snapshot);
            Assert.False(result.IsAllowed);
            Assert.Null(result.Plan);
            Assert.Contains(result.Refusals, refusal =>
                refusal.Reason == reason &&
                refusal.Code == SandboxRefusals.CodeFor(reason));
        }
    }

    [Fact]
    public void EnvironmentValidationRequiresClosedMinimalDiagnosticsDisabledContract()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();
        var minimal = DotnetDiagnosticsEnvironment.CreateMinimal(fixture.RuntimeRoot);
        Assert.Equal(5, minimal.Count);
        Assert.Equal("0", minimal[DotnetDiagnosticsEnvironment.EnableDiagnosticsName]);

        (ImmutableDictionary<string, string> Environment, SandboxRefusalReason Reason)[] cases =
        [
            (fixture.EnvironmentWith(
                    (DotnetDiagnosticsEnvironment.EnableDiagnosticsName, null)),
                SandboxRefusalReason.DiagnosticsNotDisabled),
            (fixture.EnvironmentWith(
                    (DotnetDiagnosticsEnvironment.EnableDiagnosticsName, "1")),
                SandboxRefusalReason.DiagnosticsNotDisabled),
            (fixture.EnvironmentWith(("DOTNET_STARTUP_HOOKS", "/tmp/hook")),
                SandboxRefusalReason.EnvironmentUnsafe),
            (fixture.EnvironmentWith(("DOTNET_PROFILER", "value")),
                SandboxRefusalReason.EnvironmentUnsafe),
            (fixture.EnvironmentWith(("FOO", "bar")),
                SandboxRefusalReason.EnvironmentNotMinimal),
            (fixture.EnvironmentWith((DotnetDiagnosticsEnvironment.LangName, null)),
                SandboxRefusalReason.EnvironmentNotMinimal),
            (fixture.EnvironmentWith((DotnetDiagnosticsEnvironment.PathName, "relative/bin")),
                SandboxRefusalReason.EnvironmentNotMinimal),
            (fixture.EnvironmentWith((DotnetDiagnosticsEnvironment.PathName, "/usr/bin::/bin")),
                SandboxRefusalReason.EnvironmentNotMinimal),
            (fixture.EnvironmentWith((DotnetDiagnosticsEnvironment.RootName, "/elsewhere")),
                SandboxRefusalReason.EnvironmentRuntimeMismatch),
            (fixture.EnvironmentWith((DotnetDiagnosticsEnvironment.LangName, "C\0")),
                SandboxRefusalReason.EnvironmentUnsafe),
        ];
        foreach (var (environment, reason) in cases)
        {
            var result = LinuxSandboxPlanner.Plan(
                Profile,
                fixture.Request(environment: environment),
                snapshot);
            Assert.False(result.IsAllowed);
            Assert.Null(result.Plan);
            Assert.Contains(result.Refusals, refusal =>
                refusal.Reason == reason &&
                refusal.Code == SandboxRefusals.PlanEnvironment);
        }
    }

    [Fact]
    public void UnavailableHostControlsRefusePlanWithoutFallback()
    {
        using var fixture = new SandboxFixture();
        var baseline = SandboxTestSupport.AvailableSnapshot();
        var unavailable = baseline with
        {
            Landlock = new LandlockSnapshot(null, 38),
            CgroupV2 = baseline.CgroupV2 with
            {
                AvailableControllers = ImmutableArray.Create("memory", "pids"),
            },
        };

        var result = LinuxSandboxPlanner.Plan(Profile, fixture.Request(), unavailable);

        Assert.False(result.IsAllowed);
        Assert.Null(result.Plan);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.LandlockUnavailable &&
            refusal.Code == SandboxRefusals.Unavailable);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.CgroupControllersMissing &&
            refusal.Code == SandboxRefusals.Unavailable);
    }

    [Fact]
    public void SymlinkAncestorsInRootsRuntimeOrExecutableAreRefused()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();
        var linkedParent = Path.Combine(fixture.Root, "linked-parent");
        Directory.CreateSymbolicLink(linkedParent, fixture.Root);
        var runtimeThroughLink = Path.Combine(linkedParent, "runtime");
        var roots = ImmutableArray.Create(fixture.Root);

        var linkedRuntime = LinuxSandboxPlanner.Plan(
            Profile,
            fixture.Request(
                runtimeRoot: runtimeThroughLink,
                roots: roots,
                environment: DotnetDiagnosticsEnvironment.CreateMinimal(runtimeThroughLink)),
            snapshot);
        Assert.False(linkedRuntime.IsAllowed);
        Assert.Null(linkedRuntime.Plan);
        Assert.Contains(linkedRuntime.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PrivateRuntimeInvalid &&
            refusal.Code == SandboxRefusals.PlanRuntime);

        var linkedDirectory = Path.Combine(fixture.RuntimeRoot, "linked-package");
        Directory.CreateSymbolicLink(linkedDirectory, fixture.PackageRoot);
        var linkedExecutable = Path.Combine(linkedDirectory, "worker");
        File.Copy(fixture.Executable, linkedExecutable);
        SandboxFixture.MakeExecutable(linkedExecutable);
        var linkedWorker = LinuxSandboxPlanner.Plan(
            Profile,
            fixture.Request(executable: linkedExecutable),
            snapshot);
        Assert.False(linkedWorker.IsAllowed);
        Assert.Null(linkedWorker.Plan);
        Assert.Contains(linkedWorker.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.ExecutableInvalid &&
            refusal.Code == SandboxRefusals.PlanExecutable);
    }

    [Fact]
    public void WritableRootsAreValidatedSortedAndCarriedInThePlan()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();
        var state = Directory.CreateDirectory(Path.Combine(fixture.Root, "state")).FullName;
        var cache = Directory.CreateDirectory(Path.Combine(fixture.Root, "cache")).FullName;

        var result = LinuxSandboxPlanner.Plan(
            Profile,
            fixture.Request(writableRoots: ImmutableArray.Create(state, cache)),
            snapshot);

        Assert.True(result.IsAllowed);
        Assert.Empty(result.Refusals);
        var plan = Assert.IsType<SandboxLaunchPlan>(result.Plan);
        var expected = new[] { cache, state }
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected, plan.WritableRoots.ToArray());
    }

    [Fact]
    public void InvalidWritableRootsAreRefused()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();
        var missing = Path.Combine(fixture.Root, "missing");
        var statusSymlink = Path.Combine(fixture.Root, "linked-state");
        var nestedInRuntime = Directory.CreateDirectory(
            Path.Combine(fixture.RuntimeRoot, "state")).FullName;
        var nestedInPackage = Directory.CreateDirectory(
            Path.Combine(fixture.PackageRoot, "state")).FullName;
        Directory.CreateSymbolicLink(statusSymlink, fixture.PackageRoot);

        SandboxLaunchRequest[] requests =
        [
            fixture.Request(writableRoots: ImmutableArray.Create("state")),
            fixture.Request(writableRoots: ImmutableArray.Create(missing)),
            fixture.Request(writableRoots: ImmutableArray.Create(statusSymlink)),
            fixture.Request(writableRoots: ImmutableArray.Create("/")),
            fixture.Request(writableRoots: ImmutableArray.Create("/proc")),
            fixture.Request(writableRoots: ImmutableArray.Create("/proc/self")),
            fixture.Request(writableRoots: ImmutableArray.Create("/sys/fs/cgroup")),
            fixture.Request(writableRoots: ImmutableArray.Create("/dev/shm")),
            fixture.Request(writableRoots: ImmutableArray.Create("/run/user/1000")),
            fixture.Request(writableRoots: ImmutableArray.Create("/tmp")),
            fixture.Request(writableRoots: ImmutableArray.Create(nestedInRuntime)),
            fixture.Request(writableRoots: ImmutableArray.Create(fixture.RuntimeRoot)),
            fixture.Request(writableRoots: ImmutableArray.Create(fixture.PackageRoot)),
            fixture.Request(writableRoots: ImmutableArray.Create(nestedInPackage)),
            fixture.Request(writableRoots: ImmutableArray.Create(fixture.Root)),
            fixture.Request(writableRoots: ImmutableArray.Create(
                nestedInPackage,
                nestedInPackage)),
            fixture.Request(writableRoots: ImmutableArray.CreateRange(
                Enumerable.Range(0, SandboxHelperProtocol.MaximumRootCount + 1)
                    .Select(index => Path.Combine(fixture.Root, $"writable-{index}")))),
        ];
        foreach (var request in requests)
        {
            var result = LinuxSandboxPlanner.Plan(Profile, request, snapshot);
            Assert.False(result.IsAllowed);
            Assert.Null(result.Plan);
            Assert.Contains(result.Refusals, refusal =>
                refusal.Reason == SandboxRefusalReason.WritableRootInvalid &&
                refusal.Code == SandboxRefusals.PlanRoot);
        }
    }

    [Fact]
    public void InvalidProfileLimitsRefuseBeforePlan()
    {
        using var fixture = new SandboxFixture();
        var profile = Profile with
        {
            Limits = Profile.Limits with { MemoryBytes = 0 },
        };

        var result = LinuxSandboxPlanner.Plan(
            profile,
            fixture.Request(),
            SandboxTestSupport.AvailableSnapshot());

        Assert.False(result.IsAllowed);
        Assert.Null(result.Plan);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.ProfileLimitsInvalid &&
            refusal.Code == SandboxRefusals.ProfileInvalid);
    }

    [Fact]
    public void CommandModeAllowsExecutableUnderWritableRootWhileWorkerStaysStrict()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();
        var state = Directory.CreateDirectory(Path.Combine(fixture.Root, "state")).FullName;
        var work = Directory.CreateDirectory(Path.Combine(state, "work")).FullName;
        var executable = Path.Combine(state, "tool");
        File.Copy(fixture.Executable, executable, overwrite: true);
        SandboxFixture.MakeExecutable(executable);
        var environment = SandboxCommandEnvironment.BuildForGuest(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["JAVA_HOME"] = "/usr/lib/jvm",
            },
            fixture.RuntimeRoot,
            out var environmentRefusals);
        Assert.Empty(environmentRefusals);
        var request = new SandboxLaunchRequest(
            executable,
            fixture.RuntimeRoot,
            ImmutableArray.Create(fixture.RuntimeRoot, fixture.PackageRoot),
            environment)
        {
            WritableRoots = ImmutableArray.Create(state),
            Mode = SandboxLaunchMode.Command,
            Arguments = ImmutableArray.Create("--flag", "value"),
            WorkingDirectory = work,
        };

        var result = LinuxSandboxPlanner.Plan(Profile, request, snapshot);

        Assert.True(result.IsAllowed);
        var plan = Assert.IsType<SandboxLaunchPlan>(result.Plan);
        Assert.Equal(SandboxLaunchMode.Command, plan.Mode);
        Assert.Equal(["--flag", "value"], plan.Arguments.ToArray());
        Assert.Equal(work, plan.WorkingDirectory);
        Assert.Contains(state, plan.WritableRoots);

        var workerResult = LinuxSandboxPlanner.Plan(
            Profile,
            request with
            {
                Mode = SandboxLaunchMode.Worker,
                Arguments = ImmutableArray<string>.Empty,
                WorkingDirectory = null,
                Environment = fixture.EnvironmentWith(),
            },
            snapshot);
        Assert.False(workerResult.IsAllowed);
        Assert.Null(workerResult.Plan);
        Assert.Contains(workerResult.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.ExecutableInvalid &&
            refusal.Code == SandboxRefusals.PlanExecutable);
    }

    [Fact]
    public void CommandModeRejectsInvalidEnvironmentWorkingDirectoryAndArguments()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();
        var state = Directory.CreateDirectory(Path.Combine(fixture.Root, "state")).FullName;
        var work = Directory.CreateDirectory(Path.Combine(state, "work")).FullName;
        var outsider = Directory.CreateDirectory(Path.Combine(fixture.Root, "outsider")).FullName;
        var executable = Path.Combine(state, "tool");
        File.Copy(fixture.Executable, executable, overwrite: true);
        SandboxFixture.MakeExecutable(executable);
        var environment = SandboxCommandEnvironment.BuildForGuest(
            new Dictionary<string, string>(StringComparer.Ordinal),
            fixture.RuntimeRoot,
            out _);
        SandboxLaunchRequest Base(ImmutableDictionary<string, string> env, string workingDirectory,
            ImmutableArray<string>? arguments = null) =>
            new(
                executable,
                fixture.RuntimeRoot,
                ImmutableArray.Create(fixture.RuntimeRoot, fixture.PackageRoot),
                env)
            {
                WritableRoots = ImmutableArray.Create(state),
                Mode = SandboxLaunchMode.Command,
                Arguments = arguments ?? ImmutableArray.Create("arg"),
                WorkingDirectory = workingDirectory,
            };

        var dangerousEnvironment = environment.ToBuilder();
        dangerousEnvironment["LD_PRELOAD"] = "/tmp/evil";
        var dangerous = Base(dangerousEnvironment.ToImmutable(), work);
        var dangerousResult = LinuxSandboxPlanner.Plan(Profile, dangerous, snapshot);
        Assert.False(dangerousResult.IsAllowed);
        Assert.Contains(dangerousResult.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.EnvironmentUnsafe);

        var missingTmp = Base(environment.Remove("TMPDIR"), work);
        var missingTmpResult = LinuxSandboxPlanner.Plan(Profile, missingTmp, snapshot);
        Assert.False(missingTmpResult.IsAllowed);
        Assert.Contains(missingTmpResult.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.EnvironmentNotMinimal);

        var outsideWork = Base(environment, outsider);
        var outsideWorkResult = LinuxSandboxPlanner.Plan(Profile, outsideWork, snapshot);
        Assert.False(outsideWorkResult.IsAllowed);
        Assert.Contains(outsideWorkResult.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid);

        var missingWork = Base(environment, work) with { WorkingDirectory = null };
        var missingWorkResult = LinuxSandboxPlanner.Plan(Profile, missingWork, snapshot);
        Assert.False(missingWorkResult.IsAllowed);
        Assert.Contains(missingWorkResult.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid);

        var tooLongArgument = Base(
            environment,
            work,
            ImmutableArray.Create(new string('a', 4097)));
        var tooLongResult = LinuxSandboxPlanner.Plan(Profile, tooLongArgument, snapshot);
        Assert.False(tooLongResult.IsAllowed);
        Assert.Contains(tooLongResult.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid);

        var workerCommandFields = Base(environment, work) with
        {
            Mode = SandboxLaunchMode.Worker,
            Environment = fixture.EnvironmentWith(),
        };
        var workerFieldsResult = LinuxSandboxPlanner.Plan(Profile, workerCommandFields, snapshot);
        Assert.False(workerFieldsResult.IsAllowed);
        Assert.Contains(workerFieldsResult.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid);
    }

    [Fact]
    public void RealHostPlanIsAvailableWithControlsOrTypedRefusalWithoutPlan()
    {
        using var fixture = new SandboxFixture();

        var result = LinuxSandboxPlanner.Plan(Profile, fixture.Request());

        if (result.IsAllowed)
        {
            var plan = Assert.IsType<SandboxLaunchPlan>(result.Plan);
            Assert.True(plan.Probe.IsAvailable);
            Assert.Equal(
                "0",
                plan.Environment[DotnetDiagnosticsEnvironment.EnableDiagnosticsName]);
        }
        else
        {
            Assert.Null(result.Plan);
            Assert.NotEmpty(result.Refusals);
            Assert.All(result.Refusals, refusal =>
                Assert.Equal(SandboxRefusals.Unavailable, refusal.Code));
        }
    }
}
