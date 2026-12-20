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
