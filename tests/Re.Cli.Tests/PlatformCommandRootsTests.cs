using FluentAssertions;
using Re.Cli.App;

namespace Re.Cli.Tests;

public sealed class PlatformCommandRootsTests
{
    [Theory]
    [InlineData("status")]
    [InlineData("doctor")]
    [InlineData("module")]
    public void PlatformRootsAlwaysComposeTheFullSurface(string root)
    {
        var groups = new[] { "module", "status" };
        PlatformCommandRoots.IsPlatform(root, groups).Should().BeTrue();
    }

    [Theory]
    [InlineData("recipe")]
    [InlineData("proton")]
    [InlineData("drg")]
    [InlineData("steam")]
    [InlineData("library")]
    public void DeclaredModuleRootsCanComposeLazily(string root)
    {
        var groups = new[] { "daemon", "module", "settings" };
        PlatformCommandRoots.IsPlatform(root, groups).Should().BeFalse();
    }
}
