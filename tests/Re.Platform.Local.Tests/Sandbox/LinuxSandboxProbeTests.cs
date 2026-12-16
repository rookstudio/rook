using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class LinuxSandboxProbeTests
{
    private static readonly SandboxProfile Profile = SandboxProfiles.LinuxX64ManagedV1;

    [Fact]
    public void KernelReleaseParserAcceptsDistributionSuffixesAndRejectsMalformedVersions()
    {
        Assert.True(LinuxKernelVersion.TryParse("6.17.9-arch1-1", out var parsed));
        Assert.Equal(new LinuxKernelVersion(6, 17), parsed);
        Assert.True(LinuxKernelVersion.TryParse("5.13", out var minimal));
        Assert.Equal(new LinuxKernelVersion(5, 13), minimal);
        Assert.True(LinuxKernelVersion.TryParse("6.12.0+build", out _));
        Assert.True(new LinuxKernelVersion(5, 13) < new LinuxKernelVersion(6, 0));
        Assert.True(new LinuxKernelVersion(6, 17) >= LinuxSandboxProbe.MinimumKernelVersion);

        string?[] invalid = [null, "", "5", "5.", ".5", "x.1", "5.x", "5.13foo"];
        foreach (var value in invalid)
            Assert.False(LinuxKernelVersion.TryParse(value, out _));
    }

    [Fact]
    public void CgroupV2PathParserRequiresSingleUnifiedLineAndSafeAbsolutePath()
    {
        Assert.True(LinuxSandboxProbe.TryParseCgroupV2Path(
            "0::/user.slice/user-1000.slice/session.scope\n",
            out var path));
        Assert.Equal("/user.slice/user-1000.slice/session.scope", path);
        Assert.True(LinuxSandboxProbe.TryParseCgroupV2Path("0::/\n", out var root));
        Assert.Equal("/", root);

        string?[] invalid =
        [
            null,
            "",
            "1:name:/x\n",
            "0::relative",
            "0::/a/../b",
            "0::/a//b",
            "0::/a/\n",
            "0::/a\n0::/b\n",
        ];
        foreach (var value in invalid)
            Assert.False(LinuxSandboxProbe.TryParseCgroupV2Path(value, out _));
    }

    [Fact]
    public void ControllerAndSysctlParsersAreBoundedAndSorted()
    {
        var controllers = LinuxSandboxProbe.ParseControllers("pids memory cpu memory BAD-TOKEN\n");
        Assert.Equal(new[] { "cpu", "memory", "pids" }, controllers.ToArray());
        Assert.True(LinuxSandboxProbe.ParseControllers(" ").IsEmpty);
        Assert.True(LinuxSandboxProbe.ParseControllers(null).IsEmpty);

        Assert.Equal(true, LinuxSandboxProbe.ParseSysctlBool("1"));
        Assert.Equal(true, LinuxSandboxProbe.ParseSysctlBool("Y\n"));
        Assert.Equal(false, LinuxSandboxProbe.ParseSysctlBool("0"));
        Assert.Equal(false, LinuxSandboxProbe.ParseSysctlBool("N"));
        Assert.Null(LinuxSandboxProbe.ParseSysctlBool("maybe"));
        Assert.Null(LinuxSandboxProbe.ParseSysctlBool(null));
    }

    [Fact]
    public void CompleteSnapshotIsAvailable()
    {
        var result = LinuxSandboxProbe.Evaluate(
            SandboxTestSupport.AvailableSnapshot(),
            Profile);

        Assert.True(result.IsAvailable);
        Assert.Empty(result.Refusals);
        Assert.True(LinuxSandboxProbe.Evaluate(
            SandboxTestSupport.AvailableSnapshot() with { Seccomp = SeccompMode.Disabled },
            Profile).IsAvailable);
        Assert.True(LinuxSandboxProbe.Evaluate(
            SandboxTestSupport.AvailableSnapshot() with { Seccomp = SeccompMode.Strict },
            Profile).IsAvailable);
    }

    [Fact]
    public void NonLinuxAndNonX64HostsAreRefused()
    {
        var notLinux = LinuxSandboxProbe.Evaluate(
            SandboxTestSupport.AvailableSnapshot() with { IsLinux = false },
            Profile);
        Assert.False(notLinux.IsAvailable);
        Assert.Contains(notLinux.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.NotLinux &&
            refusal.Code == SandboxRefusals.Unavailable);

        var arm = LinuxSandboxProbe.Evaluate(
            SandboxTestSupport.AvailableSnapshot() with { OsArchitecture = Architecture.Arm64 },
            Profile);
        Assert.False(arm.IsAvailable);
        Assert.Contains(arm.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.UnsupportedArchitecture &&
            refusal.Code == SandboxRefusals.Unavailable);
    }

    [Fact]
    public void MissingHostControlsYieldTypedUnavailableReasons()
    {
        var baseline = SandboxTestSupport.AvailableSnapshot();

        AssertRefused(baseline with { KernelRelease = "5.10.0" }, SandboxRefusalReason.KernelUnsupported);
        AssertRefused(baseline with { KernelRelease = null }, SandboxRefusalReason.KernelUnsupported);
        AssertRefused(
            baseline with { Landlock = new LandlockSnapshot(null, 38) },
            SandboxRefusalReason.LandlockUnavailable);
        AssertRefused(
            baseline with { Landlock = new LandlockSnapshot(3, null) },
            SandboxRefusalReason.LandlockAbiUnsupported);
        AssertRefused(
            baseline with { Seccomp = SeccompMode.Unavailable },
            SandboxRefusalReason.SeccompUnavailable);
        AssertRefused(
            baseline with { UserNamespaces = new UserNamespaceSnapshot(false, null, false, null) },
            SandboxRefusalReason.UserNamespacesUnavailable);
        AssertRefused(
            baseline with { UserNamespaces = new UserNamespaceSnapshot(true, 0, true, true) },
            SandboxRefusalReason.UserNamespacesUnavailable);
        AssertRefused(
            baseline with { UserNamespaces = new UserNamespaceSnapshot(true, 100, true, null) },
            SandboxRefusalReason.UserNamespacesUnavailable);
        AssertRefused(
            baseline with { UserNamespaces = new UserNamespaceSnapshot(true, 100, true, false) },
            SandboxRefusalReason.UserNamespacesUnavailable);
        AssertRefused(
            baseline with { AppArmor = new AppArmorSnapshot(true, "unconfined", true, false) },
            SandboxRefusalReason.AppArmorUserNamespacesRestricted);
        AssertRefused(
            baseline with { AppArmor = new AppArmorSnapshot(true, "unconfined", false, true) },
            SandboxRefusalReason.AppArmorUserNamespacesRestricted);
        AssertRefused(
            baseline with
            {
                CgroupV2 = new CgroupV2Snapshot(
                    false, null, ImmutableArray<string>.Empty, false, false, "missing"),
            },
            SandboxRefusalReason.CgroupV2Unavailable);
        AssertRefused(
            baseline with { CgroupV2 = baseline.CgroupV2 with { DirectoryWritable = false } },
            SandboxRefusalReason.CgroupDelegationUnavailable);
        AssertRefused(
            baseline with { CgroupV2 = baseline.CgroupV2 with { SubtreeControlWritable = false } },
            SandboxRefusalReason.CgroupDelegationUnavailable);

        var missingController = baseline with
        {
            CgroupV2 = baseline.CgroupV2 with
            {
                AvailableControllers = ImmutableArray.Create("memory", "pids"),
            },
        };
        var refused = LinuxSandboxProbe.Evaluate(missingController, Profile);
        Assert.False(refused.IsAvailable);
        Assert.Contains(refused.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.CgroupControllersMissing &&
            refusal.Code == SandboxRefusals.Unavailable &&
            refusal.Detail == "cpu");
    }

    [Fact]
    public void RealHostProbeReturnsTypedAvailabilityOrRefusal()
    {
        var snapshot = LinuxSandboxHostProbe.Capture();
        var result = LinuxSandboxProbe.Evaluate(snapshot, Profile);
        Assert.Equal(result.IsAvailable, result.Refusals.IsEmpty);

        if (!snapshot.IsLinux)
        {
            Assert.Contains(result.Refusals, refusal =>
                refusal.Reason == SandboxRefusalReason.NotLinux &&
                refusal.Code == SandboxRefusals.Unavailable);
            return;
        }

        if (snapshot.OsArchitecture != Architecture.X64 ||
            snapshot.ProcessArchitecture != Architecture.X64)
        {
            Assert.Contains(result.Refusals, refusal =>
                refusal.Reason == SandboxRefusalReason.UnsupportedArchitecture &&
                refusal.Code == SandboxRefusals.Unavailable);
            return;
        }

        if (result.IsAvailable)
        {
            Assert.Empty(result.Refusals);
            Assert.True(LinuxKernelVersion.TryParse(snapshot.KernelRelease, out var kernel));
            Assert.True(kernel >= LinuxSandboxProbe.MinimumKernelVersion);
            Assert.True(snapshot.Landlock.Abi is { } abi && abi >= Profile.MinimumLandlockAbi);
            Assert.NotEqual(SeccompMode.Unavailable, snapshot.Seccomp);
            Assert.True(snapshot.UserNamespaces.MaxUserNamespacesPresent);
            Assert.True(snapshot.UserNamespaces.MaxUserNamespaces is > 0);
            Assert.False(snapshot.AppArmor.RestrictUnprivilegedUserns);
            Assert.True(snapshot.CgroupV2.UnifiedV2);
            Assert.True(snapshot.CgroupV2.DirectoryWritable);
            Assert.True(snapshot.CgroupV2.SubtreeControlWritable);
            foreach (var controller in Profile.RequiredCgroupControllers)
                Assert.Contains(controller, snapshot.CgroupV2.AvailableControllers);
        }
        else
        {
            Assert.NotEmpty(result.Refusals);
            Assert.All(result.Refusals, refusal =>
                Assert.Equal(SandboxRefusals.Unavailable, refusal.Code));
        }
    }

    private static void AssertRefused(
        LinuxSandboxHostSnapshot snapshot,
        SandboxRefusalReason reason)
    {
        var result = LinuxSandboxProbe.Evaluate(snapshot, Profile);
        Assert.False(result.IsAvailable);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == reason &&
            refusal.Code == SandboxRefusals.Unavailable);
    }
}
