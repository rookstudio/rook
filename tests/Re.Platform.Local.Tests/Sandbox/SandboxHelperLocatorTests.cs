using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class SandboxHelperLocatorTests
{
    [Fact]
    public void LocatesOnlyFixedReleaseRelativePath()
    {
        using var fixture = new SandboxFixture();
        var locator = new SandboxHelperLocator(fixture.HelperReleaseRoot);

        var missing = locator.Locate();
        Assert.False(missing.IsFound);
        Assert.Null(missing.Helper);
        Assert.Contains(missing.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.HelperMissing &&
            refusal.Code == SandboxRefusals.Unavailable);

        var helperPath = fixture.WriteHelper("exit 0\n");
        var found = locator.Locate();
        Assert.True(found.IsFound);
        Assert.Empty(found.Refusals);
        Assert.Equal(helperPath, Assert.IsType<SandboxHelper>(found.Helper).Path);

        // A helper beside the fixed native/ path is never searched or accepted.
        using var otherFixture = new SandboxFixture();
        File.WriteAllText(
            Path.Combine(otherFixture.HelperReleaseRoot, "rook-sandbox"),
            "#!/bin/sh\nexit 0\n");
        SandboxFixture.MakeExecutable(Path.Combine(otherFixture.HelperReleaseRoot, "rook-sandbox"));
        Assert.False(new SandboxHelperLocator(otherFixture.HelperReleaseRoot).Locate().IsFound);
    }

    [Fact]
    public void RejectsInvalidRootsLinkedDirectoriesAndNonExecutableHelpers()
    {
        using var fixture = new SandboxFixture();
        Assert.Throws<ArgumentException>(() => new SandboxHelperLocator("relative"));
        Assert.Throws<ArgumentException>(() => new SandboxHelperLocator(""));
        Assert.Throws<ArgumentException>(() => new SandboxHelperLocator("/tmp\0bad"));

        var missingRoot = new SandboxHelperLocator(
            Path.Combine(fixture.Root, "missing-release"));
        var missing = missingRoot.Locate();
        Assert.False(missing.IsFound);
        Assert.Contains(missing.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.HelperMissing);

        if (!OperatingSystem.IsLinux())
            return;

        var directoryRoot = Path.Combine(fixture.Root, "directory-release");
        Directory.CreateDirectory(Path.Combine(directoryRoot, "native", "rook-sandbox"));
        var directory = new SandboxHelperLocator(directoryRoot).Locate();
        Assert.Contains(directory.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.HelperInvalid &&
            refusal.Code == SandboxRefusals.Unavailable);

        using var linkFixture = new SandboxFixture();
        var realHelper = Path.Combine(fixture.Root, "real-helper");
        File.WriteAllText(realHelper, "#!/bin/sh\nexit 0\n");
        SandboxFixture.MakeExecutable(realHelper);
        Directory.CreateDirectory(Path.Combine(linkFixture.HelperReleaseRoot, "native"));
        File.CreateSymbolicLink(
            Path.Combine(linkFixture.HelperReleaseRoot, "native", "rook-sandbox"),
            realHelper);
        var linked = new SandboxHelperLocator(linkFixture.HelperReleaseRoot).Locate();
        Assert.Contains(linked.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.HelperInvalid);

        using var modeFixture = new SandboxFixture();
        var helper = modeFixture.WriteHelper("exit 0\n");
        File.SetUnixFileMode(helper, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.Contains(
            new SandboxHelperLocator(modeFixture.HelperReleaseRoot).Locate().Refusals,
            refusal => refusal.Reason == SandboxRefusalReason.HelperInvalid);

        File.SetUnixFileMode(helper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(
            helper,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupWrite);
        Assert.Contains(
            new SandboxHelperLocator(modeFixture.HelperReleaseRoot).Locate().Refusals,
            refusal => refusal.Reason == SandboxRefusalReason.HelperInvalid);
    }
}
