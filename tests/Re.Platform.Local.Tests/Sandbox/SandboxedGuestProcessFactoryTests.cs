using System.Collections.Immutable;
using System.Text;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class SandboxedGuestProcessFactoryTests
{
    private const string CgroupParent = "/sys/fs/cgroup/user.slice/test";

    [Fact]
    public void BuildsConfinedCommandPlanAndHostHelperSession()
    {
        using var fixture = new SandboxFixture();
        fixture.PrepareModuleWorkerRelease();
        var layout = PrepareGuest(fixture);
        var executable = layout.WriteExecutable("tool");
        var spec = new ProcessSessionSpec(
            executable,
            ["--flag", "value with space"],
            layout.State,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["JAVA_HOME"] = "/usr/lib/jvm",
                ["CUSTOM_SETTING"] = "custom-value",
            })
        {
            Censor = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["secret-literal"] = "[secret]",
            },
        };
        var factory = new SandboxedGuestProcessFactory(
            fixture.HelperReleaseRoot,
            captureSnapshot: SandboxTestSupport.AvailableSnapshot);

        var result = factory.Build(layout.Guest, spec);

        Assert.True(result.IsAllowed, Describe(result.Refusals));
        var process = Assert.IsType<SandboxedGuestProcess>(result.Process);
        var plan = process.Plan;
        Assert.Equal(SandboxLaunchMode.Command, plan.Mode);
        Assert.Equal(executable, plan.Executable);
        Assert.Equal(["--flag", "value with space"], plan.Arguments.ToArray());
        Assert.Equal(layout.State, plan.WorkingDirectory);
        Assert.Equal(SandboxedGuestProcessFactory.DefaultLimits, plan.Limits);
        Assert.Contains(layout.State, plan.WritableRoots);
        Assert.Contains(layout.Cache, plan.WritableRoots);
        Assert.Contains(layout.Content, plan.ReadOnlyRoots);
        var runtimeRoot = Path.Combine(
            fixture.HelperReleaseRoot,
            "sandbox",
            "module-worker");
        Assert.Equal(runtimeRoot, plan.PrivateRuntimeRoot);
        Assert.Contains(runtimeRoot, plan.ReadOnlyRoots);
        Assert.Contains(layout.Snapshot, plan.ReadOnlyRoots);
        Assert.Equal("C", plan.Environment["LANG"]);
        Assert.Equal("/usr/local/bin:/usr/bin:/bin", plan.Environment["PATH"]);
        Assert.Equal("/tmp", plan.Environment["TMPDIR"]);
        Assert.Equal(runtimeRoot, plan.Environment["DOTNET_ROOT"]);
        Assert.Equal("0", plan.Environment["DOTNET_EnableDiagnostics"]);
        Assert.Equal("1", plan.Environment["DOTNET_NOLOGO"]);
        Assert.Equal("/usr/lib/jvm", plan.Environment["JAVA_HOME"]);
        Assert.Equal("custom-value", plan.Environment["CUSTOM_SETTING"]);

        var session = process.Session;
        var helperPath = Path.Combine(
            fixture.HelperReleaseRoot,
            "native",
            "rook-sandbox");
        Assert.Equal(helperPath, session.Executable);
        Assert.Empty(session.Arguments);
        Assert.Equal(fixture.HelperReleaseRoot, session.WorkingDirectory);
        Assert.Empty(session.Environment);
        Assert.True(session.ScrubSensitiveEnvironment);
        Assert.Equal("[secret]", session.Censor["secret-literal"]);
        Assert.NotNull(session.StandardInput);
        var expectedRequest = Encoding.UTF8.GetString(
            SandboxHelperProtocol.EncodeRequest(plan, CgroupParent));
        Assert.Equal(expectedRequest, session.StandardInput);
        var request = session.StandardInput!;
        Assert.StartsWith("rook-sandbox-request 1\n", request);
        Assert.Contains(
            "mode " + Convert.ToHexString(Encoding.UTF8.GetBytes("command")) + "\n",
            request);
        Assert.Contains(
            "argument " + Convert.ToHexString(Encoding.UTF8.GetBytes("--flag")) + "\n",
            request);
        Assert.Contains(
            "working-directory " + Convert.ToHexString(Encoding.UTF8.GetBytes(layout.State)) + "\n",
            request);
        Assert.EndsWith(
            "cgroup-parent " + Convert.ToHexString(Encoding.UTF8.GetBytes(CgroupParent)) + "\n",
            request);
        Assert.DoesNotContain("secret-literal", request);
    }

    [Fact]
    public void BuildFromRootsSupportsReadAndWritableRootLists()
    {
        using var fixture = new SandboxFixture();
        fixture.PrepareModuleWorkerRelease();
        var layout = PrepareGuest(fixture);
        var executable = layout.WriteExecutable("tool");
        var spec = new ProcessSessionSpec(
            executable,
            ["arg"],
            layout.State,
            new Dictionary<string, string>(StringComparer.Ordinal));
        var factory = new SandboxedGuestProcessFactory(
            fixture.HelperReleaseRoot,
            captureSnapshot: SandboxTestSupport.AvailableSnapshot);

        var result = factory.BuildFromRoots(
            [layout.Content],
            [layout.State],
            spec);

        Assert.True(result.IsAllowed, Describe(result.Refusals));
        var plan = Assert.IsType<SandboxedGuestProcess>(result.Process).Plan;
        Assert.Equal(SandboxLaunchMode.Command, plan.Mode);
        Assert.Contains(layout.Content, plan.ReadOnlyRoots);
        Assert.Contains(layout.State, plan.WritableRoots);
    }

    [Fact]
    public void BuildIncludesAdditionalResolvedRootsInCommandPlan()
    {
        using var fixture = new SandboxFixture();
        fixture.PrepareModuleWorkerRelease();
        var snapshot = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "module-snapshot")).FullName;
        var primary = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "store-primary")).FullName;
        var additional = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "store-additional")).FullName;
        var state = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "module-state")).FullName;
        var cache = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "module-cache")).FullName;
        Assert.True(
            ModuleSandboxGrants.TryParse("""
                {
                  "schemaVersion": 1,
                  "state": [{ "name": "data", "maxBytes": 1048576 }],
                  "cache": [{ "name": "scratch", "maxBytes": 1048576 }],
                  "roots": [
                    { "name": "kernel-store", "role": "content-store", "access": "write" }
                  ]
                }
                """,
                out var grants,
                out var error),
            error);
        var guest = new SandboxGuestModule(
            "fixture",
            snapshot,
            "Fixture.dll",
            "Fixture.Entry",
            grants!,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["kernel-store"] = primary,
            },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["data"] = state,
                ["scratch"] = cache,
            },
            ImmutableArray.Create(state, cache))
        {
            ResolvedAdditionalRoots = new Dictionary<string, IReadOnlyList<string>>(
                StringComparer.Ordinal)
            {
                ["kernel-store"] = [additional],
            },
        };
        var executable = Path.Combine(additional, "tool");
        File.WriteAllText(executable, "#!/bin/sh\necho guest-command\n");
        SandboxFixture.MakeExecutable(executable);
        var spec = new ProcessSessionSpec(
            executable,
            ["arg"],
            additional,
            new Dictionary<string, string>(StringComparer.Ordinal));
        var factory = new SandboxedGuestProcessFactory(
            fixture.HelperReleaseRoot,
            captureSnapshot: SandboxTestSupport.AvailableSnapshot);

        var result = factory.Build(guest, spec);

        Assert.True(result.IsAllowed, Describe(result.Refusals));
        var plan = Assert.IsType<SandboxedGuestProcess>(result.Process).Plan;
        Assert.Contains(primary, plan.WritableRoots);
        Assert.Contains(additional, plan.WritableRoots);
        Assert.Equal(additional, plan.WorkingDirectory);
    }

    [Fact]
    public void RejectsGuestPathsOutsideGrantedRoots()
    {
        using var fixture = new SandboxFixture();
        fixture.PrepareModuleWorkerRelease();
        var layout = PrepareGuest(fixture);
        var validExecutable = layout.WriteExecutable("tool");
        var outsider = Directory.CreateDirectory(Path.Combine(fixture.Root, "outsider")).FullName;
        var outsiderExecutable = Path.Combine(outsider, "tool");
        File.WriteAllText(outsiderExecutable, "#!/bin/sh\nexit 0\n");
        SandboxFixture.MakeExecutable(outsiderExecutable);
        var linkedExecutable = Path.Combine(layout.State, "linked-tool");
        File.CreateSymbolicLink(linkedExecutable, outsiderExecutable);
        var factory = new SandboxedGuestProcessFactory(
            fixture.HelperReleaseRoot,
            captureSnapshot: SandboxTestSupport.AvailableSnapshot);

        var outsideExecutable = factory.Build(
            layout.Guest,
            Spec(outsiderExecutable, outsider, new Dictionary<string, string>()));
        Assert.False(outsideExecutable.IsAllowed);
        Assert.Contains(outsideExecutable.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.ExecutableInvalid &&
            refusal.Code == SandboxRefusals.PlanExecutable);

        var linked = factory.Build(
            layout.Guest,
            Spec(linkedExecutable, layout.State, new Dictionary<string, string>()));
        Assert.False(linked.IsAllowed);
        Assert.Contains(linked.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.ExecutableInvalid &&
            refusal.Code == SandboxRefusals.PlanExecutable);

        var outsideWorkingDirectory = factory.Build(
            layout.Guest,
            Spec(validExecutable, outsider, new Dictionary<string, string>()));
        Assert.False(outsideWorkingDirectory.IsAllowed);
        Assert.Contains(outsideWorkingDirectory.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid &&
            refusal.Code == SandboxRefusals.PlanInvalid);

        var missingWorkingDirectory = factory.Build(
            layout.Guest,
            Spec(
                validExecutable,
                Path.Combine(layout.State, "missing"),
                new Dictionary<string, string>()));
        Assert.False(missingWorkingDirectory.IsAllowed);
        Assert.Contains(missingWorkingDirectory.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid);
    }

    [Fact]
    public void RejectsDangerousEnvironmentKeysInvalidValuesAndBounds()
    {
        using var fixture = new SandboxFixture();
        fixture.PrepareModuleWorkerRelease();
        var layout = PrepareGuest(fixture);
        var executable = layout.WriteExecutable("tool");
        var factory = new SandboxedGuestProcessFactory(
            fixture.HelperReleaseRoot,
            captureSnapshot: SandboxTestSupport.AvailableSnapshot);

        foreach (var key in new[]
                 {
                     "LD_PRELOAD", "ld_preload", "DOTNET_STARTUP_HOOKS",
                     "JAVA_TOOL_OPTIONS", "TMPDIR", "BASH_ENV",
                 })
        {
            var result = factory.Build(
                layout.Guest,
                Spec(
                    executable,
                    layout.State,
                    new Dictionary<string, string> { [key] = "/tmp/x" }));
            Assert.False(result.IsAllowed, key);
            Assert.Contains(result.Refusals, refusal =>
                refusal.Reason == SandboxRefusalReason.EnvironmentUnsafe &&
                refusal.Code == SandboxRefusals.PlanEnvironment);
        }

        var relativePath = factory.Build(
            layout.Guest,
            Spec(
                executable,
                layout.State,
                new Dictionary<string, string> { ["PATH"] = "relative/bin" }));
        Assert.False(relativePath.IsAllowed);
        Assert.Contains(relativePath.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.EnvironmentNotMinimal);

        var tooManyEnvironment = factory.Build(
            layout.Guest,
            Spec(
                executable,
                layout.State,
                Enumerable.Range(0, 33).ToDictionary(
                    index => $"VAR_{index}",
                    index => "value",
                    StringComparer.Ordinal)));
        Assert.False(tooManyEnvironment.IsAllowed);
        Assert.Contains(tooManyEnvironment.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.EnvironmentNotMinimal);

        var tooManyArguments = factory.Build(
            layout.Guest,
            new ProcessSessionSpec(
                executable,
                Enumerable.Repeat("a", 129).ToArray(),
                layout.State,
                new Dictionary<string, string>()));
        Assert.False(tooManyArguments.IsAllowed);
        Assert.Contains(tooManyArguments.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid);

        var controlArgument = factory.Build(
            layout.Guest,
            new ProcessSessionSpec(
                executable,
                ["bad\nargument"],
                layout.State,
                new Dictionary<string, string>()));
        Assert.False(controlArgument.IsAllowed);
        Assert.Contains(controlArgument.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid);
    }

    [Fact]
    public void RejectsMissingOrInvalidHelperAndIgnoresGuestStandardInput()
    {
        using var fixture = new SandboxFixture();
        var layout = PrepareGuest(fixture);
        var executable = layout.WriteExecutable("tool");
        var factory = new SandboxedGuestProcessFactory(
            fixture.HelperReleaseRoot,
            captureSnapshot: SandboxTestSupport.AvailableSnapshot);

        var missingHelper = factory.Build(
            layout.Guest,
            Spec(executable, layout.State, new Dictionary<string, string>()));
        Assert.False(missingHelper.IsAllowed);
        Assert.Null(missingHelper.Process);
        Assert.Contains(missingHelper.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.HelperMissing &&
            refusal.Code == SandboxRefusals.Unavailable);

        fixture.PrepareModuleWorkerRelease();
        if (!OperatingSystem.IsWindows())
        {
            var helperPath = Path.Combine(
                fixture.HelperReleaseRoot,
                "native",
                "rook-sandbox");
            File.SetUnixFileMode(
                helperPath,
                File.GetUnixFileMode(helperPath) | UnixFileMode.GroupWrite);
            var invalidHelper = factory.Build(
                layout.Guest,
                Spec(executable, layout.State, new Dictionary<string, string>()));
            Assert.False(invalidHelper.IsAllowed);
            Assert.Contains(invalidHelper.Refusals, refusal =>
                refusal.Reason == SandboxRefusalReason.HelperInvalid &&
                refusal.Code == SandboxRefusals.Unavailable);
            File.SetUnixFileMode(
                helperPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var allowed = factory.Build(
            layout.Guest,
            new ProcessSessionSpec(
                executable,
                [],
                layout.State,
                new Dictionary<string, string>())
            {
                StandardInput = "guest-supplied-stdin",
            });
        Assert.True(allowed.IsAllowed, Describe(allowed.Refusals));
        var session = Assert.IsType<SandboxedGuestProcess>(allowed.Process).Session;
        Assert.StartsWith("rook-sandbox-request 1\n", session.StandardInput);
        Assert.NotEqual("guest-supplied-stdin", session.StandardInput);
    }

    private static string Describe(ImmutableArray<SandboxRefusal> refusals) =>
        string.Join("; ", refusals.Select(refusal => $"{refusal.Code}:{refusal.Detail}"));

    private static ProcessSessionSpec Spec(
        string executable,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment) =>
        new(executable, [], workingDirectory, environment);

    private static GuestLayout PrepareGuest(SandboxFixture fixture)
    {
        var snapshot = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "module-snapshot")).FullName;
        var content = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "content")).FullName;
        var state = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "module-state")).FullName;
        var cache = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "module-cache")).FullName;
        Assert.True(
            ModuleSandboxGrants.TryParse("""
                {
                  "schemaVersion": 1,
                  "state": [{ "name": "data", "maxBytes": 1048576 }],
                  "cache": [{ "name": "scratch", "maxBytes": 1048576 }],
                  "roots": [{ "name": "game", "role": "game", "access": "read" }]
                }
                """,
                out var grants,
                out var error),
            error);
        var guest = new SandboxGuestModule(
            "fixture",
            snapshot,
            "Fixture.dll",
            "Fixture.Entry",
            grants!,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["game"] = content },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["data"] = state,
                ["scratch"] = cache,
            },
            ImmutableArray.Create(state, cache));
        return new GuestLayout(guest, snapshot, content, state, cache);
    }

    private sealed record GuestLayout(
        SandboxGuestModule Guest,
        string Snapshot,
        string Content,
        string State,
        string Cache)
    {
        internal string WriteExecutable(string name)
        {
            var path = Path.Combine(State, name);
            File.WriteAllText(path, "#!/bin/sh\necho guest-command\n");
            SandboxFixture.MakeExecutable(path);
            return path;
        }
    }
}
