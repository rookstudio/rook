using System.Collections.Immutable;
using System.Text;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class SandboxHelperProtocolTests
{
    private static readonly SandboxProfile Profile = SandboxProfiles.LinuxX64ManagedV1;

    [Fact]
    public void EncodeRequestEmitsSortedWritableRootLines()
    {
        using var fixture = new SandboxFixture();
        var state = Directory.CreateDirectory(Path.Combine(fixture.Root, "state")).FullName;
        var cache = Directory.CreateDirectory(Path.Combine(fixture.Root, "cache")).FullName;
        var planned = LinuxSandboxPlanner.Plan(
            Profile,
            fixture.Request(writableRoots: ImmutableArray.Create(state, cache)),
            SandboxTestSupport.AvailableSnapshot());
        Assert.True(planned.IsAllowed);
        var plan = Assert.IsType<SandboxLaunchPlan>(planned.Plan);

        var bytes = SandboxHelperProtocol.EncodeRequest(
            plan,
            "/sys/fs/cgroup/user.slice/test");
        var text = Encoding.UTF8.GetString(bytes);

        Assert.StartsWith("rook-sandbox-request 1\n", text);
        var expected = new[] { cache, state }
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path =>
                "writable-root " + Convert.ToHexString(Encoding.UTF8.GetBytes(path)))
            .ToArray();
        var actual = text.Split('\n')
            .Where(line => line.StartsWith("writable-root ", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ValidateBoundsRejectsTooManyOrOversizedWritableRoots()
    {
        using var fixture = new SandboxFixture();
        var planned = LinuxSandboxPlanner.Plan(
            Profile,
            fixture.Request(),
            SandboxTestSupport.AvailableSnapshot());
        var plan = Assert.IsType<SandboxLaunchPlan>(planned.Plan);

        var tooMany = plan with
        {
            WritableRoots = ImmutableArray.CreateRange(
                Enumerable.Range(0, SandboxHelperProtocol.MaximumRootCount + 1)
                    .Select(index => $"/state/{index}")),
        };
        Assert.Contains(SandboxHelperProtocol.ValidateBounds(tooMany), refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid &&
            refusal.Code == SandboxRefusals.PlanInvalid);

        var tooLong = plan with
        {
            WritableRoots = ImmutableArray.Create(
                "/" + new string('a', SandboxHelperProtocol.MaximumPathLength)),
        };
        Assert.Contains(SandboxHelperProtocol.ValidateBounds(tooLong), refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid &&
            refusal.Code == SandboxRefusals.PlanInvalid);
    }

    [Fact]
    public void EncodeRequestEmitsCommandModeFieldsBeforeCgroupParent()
    {
        using var fixture = new SandboxFixture();
        var state = Directory.CreateDirectory(Path.Combine(fixture.Root, "state")).FullName;
        var work = Directory.CreateDirectory(Path.Combine(state, "work")).FullName;
        var executable = Path.Combine(state, "tool");
        File.Copy(fixture.Executable, executable, overwrite: true);
        SandboxFixture.MakeExecutable(executable);
        var environment = SandboxCommandEnvironment.BuildForGuest(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["TOOL_VAR"] = "value" },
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
            Arguments = ImmutableArray.Create("--flag", ""),
            WorkingDirectory = work,
        };
        var planned = LinuxSandboxPlanner.Plan(
            Profile,
            request,
            SandboxTestSupport.AvailableSnapshot());
        Assert.True(planned.IsAllowed, string.Join("; ", planned.Refusals.Select(r => $"{r.Code}:{r.Detail}")));
        var plan = Assert.IsType<SandboxLaunchPlan>(planned.Plan);

        var bytes = SandboxHelperProtocol.EncodeRequest(
            plan,
            "/sys/fs/cgroup/user.slice/test");
        var text = Encoding.UTF8.GetString(bytes);
        var lines = text.Split('\n');

        Assert.Equal(
            "mode " + Convert.ToHexString(Encoding.UTF8.GetBytes("command")),
            lines.Single(line => line.StartsWith("mode ", StringComparison.Ordinal)));
        var arguments = lines
            .Where(line => line.StartsWith("argument ", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(
            new[]
            {
                "--flag",
                "",
            }.Select(value =>
                "argument " + Convert.ToHexString(Encoding.UTF8.GetBytes(value))),
            arguments);
        Assert.Contains(
            "working-directory " + Convert.ToHexString(Encoding.UTF8.GetBytes(work)),
            lines);
        Assert.Equal(
            "cgroup-parent " + Convert.ToHexString(Encoding.UTF8.GetBytes(
                "/sys/fs/cgroup/user.slice/test")),
            lines[^2]);
    }

    [Fact]
    public void ValidateBoundsEnforcesCommandArgumentAndWorkingDirectoryLimits()
    {
        using var fixture = new SandboxFixture();
        var planned = LinuxSandboxPlanner.Plan(
            Profile,
            fixture.Request(),
            SandboxTestSupport.AvailableSnapshot());
        var plan = Assert.IsType<SandboxLaunchPlan>(planned.Plan);

        var tooMany = plan with
        {
            Mode = SandboxLaunchMode.Command,
            Arguments = ImmutableArray.CreateRange(
                Enumerable.Range(0, SandboxHelperProtocol.MaximumArgumentCount + 1)
                    .Select(index => $"arg-{index}")),
            WorkingDirectory = fixture.RuntimeRoot,
            WritableRoots = ImmutableArray.Create(fixture.PackageRoot),
        };
        Assert.Contains(SandboxHelperProtocol.ValidateBounds(tooMany), refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid);

        var tooLong = plan with
        {
            Mode = SandboxLaunchMode.Command,
            Arguments = ImmutableArray.Create(new string('a', 4097)),
            WorkingDirectory = fixture.RuntimeRoot,
        };
        Assert.Contains(SandboxHelperProtocol.ValidateBounds(tooLong), refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid);

        var workerWithArguments = plan with
        {
            Arguments = ImmutableArray.Create("unexpected"),
        };
        Assert.Contains(SandboxHelperProtocol.ValidateBounds(workerWithArguments), refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid);
    }

    [Fact]
    public void ParseRefusalMapsWritableRootInvalidToken()
    {
        var refusals = SandboxHelperProtocol.ParseRefusal(
            "rook-sandbox-refusal sandbox.plan.root writable_root_invalid writable root overlaps a read-only root\n");
        var refusal = Assert.Single(refusals);
        Assert.Equal(SandboxRefusalReason.WritableRootInvalid, refusal.Reason);
        Assert.Equal(SandboxRefusals.PlanRoot, refusal.Code);
        Assert.Equal("writable root overlaps a read-only root", refusal.Detail);
    }
}
