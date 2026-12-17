using Re.LauncherHost;
using FluentAssertions;
using Re.Cli.App;
using Re.Platform.Local;

namespace Re.Cli.Tests;

public sealed class HostInfoTests
{
    [Fact]
    public void HostInfoExposesTheActiveProfileAndLauncher()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var paths = ProductPaths.FromProfileRoot(root);
        var info = new HostInfo("/opt/rook/rl", paths, isDaemon: false);

        info.Executable.Should().Be("/opt/rook/rl");
        info.BaseDirectory.Should().Be(Path.GetFullPath(AppContext.BaseDirectory));
        info.ProductData.Should().Be(Path.Combine(root, "data", "rook"));
        info.ActiveRoot.Should().Be(Path.GetFullPath(root));
        info.DaemonSocket.Should().Be(paths.DaemonSocket);
        info.IsDaemon.Should().BeFalse();
    }

    [Fact]
    public void HostInfoReportsAPortableRootAsActive()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var paths = ProductPaths.FromPortableRoot(root);
        var info = new HostInfo("/opt/rook/rl", paths, isDaemon: true);

        info.ActiveRoot.Should().Be(Path.GetFullPath(root));
        info.IsDaemon.Should().BeTrue();
    }
}
