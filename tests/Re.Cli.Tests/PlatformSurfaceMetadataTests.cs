using Re.LauncherHost;
using FluentAssertions;
using Re.Cli;
using Re.Cli.App;

namespace Re.Cli.Tests;

public sealed class PlatformSurfaceMetadataTests
{
    [Theory]
    [InlineData("status")]
    [InlineData("doctor")]
    [InlineData("module")]
    public void PlatformRootsAlwaysComposeTheFullSurface(string root)
    {
        var groups = new[] { "module", "status" };
        PlatformSurfaceMetadata.IsPlatformRoot(root, groups).Should().BeTrue();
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
        PlatformSurfaceMetadata.IsPlatformRoot(root, groups).Should().BeFalse();
    }
}
