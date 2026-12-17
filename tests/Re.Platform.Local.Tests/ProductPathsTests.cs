using FluentAssertions;

namespace Re.Platform.Local.Tests;

public sealed class ProductPathsTests
{
    [Fact]
    public void ExplicitRootsKeepProductStateSeparate()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var paths = new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"));

        paths.Data.Should().Be(Path.Combine(root, "data", "rook"));
        paths.Config.Should().Be(Path.Combine(root, "config", "rook"));
        paths.Cache.Should().Be(Path.Combine(root, "cache", "rook"));
        paths.Store.Should().Be(Path.Combine(root, "data", "rook", "product.db"));
        paths.KernelWorkspace.Should().Be(
            Path.Combine(root, "data", "rook", "kernel"));
        paths.UserModules.Should().Be(
            Path.Combine(root, "data", "rook", "user-modules"));
    }

    [Fact]
    public void ProfileRootKeepsStateUnderTheProfileWithoutClaimingPortable()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        var paths = ProductPaths.FromProfileRoot(root);

        paths.ProfileRoot.Should().Be(Path.GetFullPath(root));
        paths.PortableRoot.Should().BeNull();
        paths.Data.Should().Be(Path.Combine(root, "data", "rook"));
        paths.Config.Should().Be(Path.Combine(root, "config", "rook"));
        paths.Cache.Should().Be(Path.Combine(root, "cache", "rook"));
        paths.RuntimeRoot.Should().Be(Path.Combine(root, "run", "rook"));
        paths.DaemonSocket.Should().Be(Path.Combine(
            root, "run", "rook", OperatingSystem.IsWindows() ? "daemon.endpoint" : "daemon.sock"));
    }

    [Fact]
    public void ProfileEnvironmentVariableWinsOverPortable()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(root, "profile");
        var portable = Path.Combine(root, "portable");
        using var environment = new EnvironmentScope(
            (ProductPaths.ProfileRootVariable, profile),
            (ProductPaths.PortableRootVariable, portable),
            ("HOME", Path.Combine(root, "home")));

        var paths = ProductPaths.FromEnvironment();

        paths.ProfileRoot.Should().Be(Path.GetFullPath(profile));
        paths.PortableRoot.Should().BeNull();
        paths.Data.Should().Be(Path.Combine(profile, "data", "rook"));
    }

    [Fact]
    public void ProfilePlatformPathsUseRawSiblingRoots()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var paths = ProductPaths.FromProfileRoot(root);

        var platform = SystemPlatformPaths.FromProfileRoot(paths);

        platform.DataHome.Should().Be(Path.Combine(root, "data"));
        platform.ConfigHome.Should().Be(Path.Combine(root, "config"));
        platform.CacheHome.Should().Be(Path.Combine(root, "cache"));
    }

    [Fact]
    public void ExplicitPortableRootWinsOverAnAmbientProfile()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(root, "profile");
        var portable = Path.Combine(root, "portable");
        using var environment = new EnvironmentScope(
            (ProductPaths.ProfileRootVariable, profile));

        var paths = ProductPaths.FromEnvironment(portable);

        paths.PortableRoot.Should().Be(Path.GetFullPath(portable));
        paths.ProfileRoot.Should().BeNull();
        paths.Data.Should().Be(Path.Combine(portable, "data", "rook"));
    }

    [Fact]
    public void PortableRootKeepsEveryProfileDirectoryUnderOneDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        var paths = ProductPaths.FromPortableRoot(root);

        paths.PortableRoot.Should().Be(Path.GetFullPath(root));
        paths.Data.Should().Be(Path.Combine(root, "data", "rook"));
        paths.Config.Should().Be(Path.Combine(root, "config", "rook"));
        paths.Cache.Should().Be(Path.Combine(root, "cache", "rook"));
        paths.RuntimeRoot.Should().Be(Path.Combine(root, "run", "rook"));
        paths.Store.Should().Be(Path.Combine(root, "data", "rook", "product.db"));
    }

    [Fact]
    public void PortableEnvironmentVariableSelectsThePortableProfile()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var environment = new EnvironmentScope(
            ("RL_PORTABLE_ROOT", root),
            ("HOME", Path.Combine(root, "home")));

        var paths = ProductPaths.FromEnvironment();

        paths.PortableRoot.Should().Be(Path.GetFullPath(root));
        paths.Data.Should().Be(Path.Combine(root, "data", "rook"));
    }

    [Fact]
    public void PortableMarkerBesideTheExecutableWinsWithoutAnEnvironmentVariable()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, ProductPaths.PortableMarker), string.Empty);
        using var environment = new EnvironmentScope(("RL_PORTABLE_ROOT", null));

        var paths = ProductPaths.FromEnvironment(markerDirectory: root);

        paths.PortableRoot.Should().Be(Path.GetFullPath(root));
        paths.Data.Should().Be(Path.Combine(root, "data", "rook"));
    }

    [Fact]
    public void ExplicitPortableRootWinsOverTheMarker()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var marker = Path.Combine(root, "marker");
        var explicitRoot = Path.Combine(root, "explicit");
        Directory.CreateDirectory(marker);
        File.WriteAllText(Path.Combine(marker, ProductPaths.PortableMarker), string.Empty);

        var paths = ProductPaths.FromEnvironment(explicitRoot, marker);

        paths.PortableRoot.Should().Be(Path.GetFullPath(explicitRoot));
        paths.Data.Should().Be(Path.Combine(explicitRoot, "data", "rook"));
    }

    [Fact]
    public void PortablePlatformPathsUseRawSiblingRoots()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var paths = ProductPaths.FromPortableRoot(root);

        var platform = SystemPlatformPaths.FromPortableRoot(paths);

        platform.DataHome.Should().Be(Path.Combine(root, "data"));
        platform.ConfigHome.Should().Be(Path.Combine(root, "config"));
        platform.CacheHome.Should().Be(Path.Combine(root, "cache"));
    }

    [Fact]
    public void EnvironmentPathsRespectAnIsolatedHome()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var environment = new EnvironmentScope(
            ("HOME", root),
            ("XDG_DATA_HOME", null),
            ("XDG_CONFIG_HOME", null),
            ("XDG_CACHE_HOME", null));

        var paths = ProductPaths.FromEnvironment();

        paths.Data.Should().Be(Path.Combine(root, ".local", "share", "rook"));
        paths.Config.Should().Be(Path.Combine(root, ".config", "rook"));
        paths.Cache.Should().Be(Path.Combine(root, ".cache", "rook"));
    }

    [Fact]
    public void EmptyOrRelativeXdgVariablesFallBackToHome()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var environment = new EnvironmentScope(
            ("HOME", root),
            ("XDG_DATA_HOME", ""),
            ("XDG_CONFIG_HOME", "relative/config"),
            ("XDG_CACHE_HOME", " "),
            ("XDG_RUNTIME_DIR", "relative/runtime"));

        var paths = ProductPaths.FromEnvironment();

        paths.Data.Should().Be(Path.Combine(root, ".local", "share", "rook"));
        paths.Config.Should().Be(Path.Combine(root, ".config", "rook"));
        paths.Cache.Should().Be(Path.Combine(root, ".cache", "rook"));
        paths.RuntimeRoot.Should().Be(Path.Combine(paths.Data, "run"));
    }

    [Fact]
    public void AnExplicitDaemonSocketOverrideWins()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var environment = new EnvironmentScope(
            ("ROOK_RL_DAEMON_SOCKET", Path.Combine(root, "core.sock")),
            ("XDG_RUNTIME_DIR", null));

        var paths = ProductPaths.FromEnvironment();

        paths.DaemonSocket.Should().Be(Path.Combine(root, "core.sock"));
        paths.DaemonPid.Should().Be(Path.Combine(root, "daemon.pid"));
        paths.DaemonLock.Should().Be(Path.Combine(root, "core.sock.lock"));
        if (!OperatingSystem.IsWindows())
            paths.DaemonToken.Should().Be(Path.Combine(root, "daemon.token"));
    }

    [Fact]
    public void ExplicitPortableAndProfileRootsIgnoreAnAmbientSocketOverride()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var overrideSocket = Path.Combine(root, "ambient.sock");
        using var environment = new EnvironmentScope(("ROOK_RL_DAEMON_SOCKET", overrideSocket));

        var portable = ProductPaths.FromPortableRoot(Path.Combine(root, "portable"));
        portable.DaemonSocket.Should().Be(Path.Combine(
            root, "portable", "run", "rook", "daemon.sock"));

        var profile = ProductPaths.FromProfileRoot(Path.Combine(root, "profile"));
        profile.DaemonSocket.Should().Be(Path.Combine(
            root, "profile", "run", "rook", "daemon.sock"));
    }

    [Fact]
    public void XdgRuntimeDirectoryAlignsSocketPidTokenAndLockPaths()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var runtimeDir = Path.Combine(root, "runtime");
        using var environment = new EnvironmentScope(
            ("ROOK_RL_DAEMON_SOCKET", null),
            ("XDG_RUNTIME_DIR", runtimeDir),
            ("XDG_DATA_HOME", Path.Combine(root, "data")),
            ("HOME", Path.Combine(root, "home")));

        var paths = ProductPaths.FromEnvironment();

        paths.RuntimeRoot.Should().Be(Path.Combine(runtimeDir, "rook"));
        paths.DaemonSocket.Should().Be(Path.Combine(runtimeDir, "rook", "daemon.sock"));
        paths.DaemonPid.Should().Be(Path.Combine(runtimeDir, "rook", "daemon.pid"));
        paths.DaemonToken.Should().Be(Path.Combine(runtimeDir, "rook", "daemon.token"));
        paths.DaemonLock.Should().Be(Path.Combine(runtimeDir, "rook", "daemon.sock.lock"));
    }

    [Fact]
    public void WindowsInstallLayoutSeparatesBinariesFromUserData()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var local = Path.Combine(root, "local");
        var roaming = Path.Combine(root, "roaming");
        using var environment = new EnvironmentScope(("ROOK_RL_DAEMON_SOCKET", null));

        var paths = ProductPaths.ForWindows(local, roaming);

        paths.Data.Should().Be(Path.Combine(local, "rook"));
        paths.Config.Should().Be(Path.Combine(roaming, "rook"));
        paths.Cache.Should().Be(Path.Combine(local, "rook", "cache"));
        paths.RuntimeRoot.Should().Be(Path.Combine(local, "rook", "run"));
        paths.CliRoot.Should().Be(Path.Combine(local, "Programs", "Rook", "bin"));
        paths.DesktopRoot.Should().Be(Path.Combine(local, "Programs", "Rook", "app"));
        if (OperatingSystem.IsWindows())
        {
            paths.DaemonSocket.Should().Be(
                Path.Combine(local, "rook", "run", "daemon.endpoint"));
        }
    }

    [Fact]
    public void WindowsDefaultsUseApplicationDataAndTheEndpointRecord()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var environment = new EnvironmentScope(("ROOK_RL_DAEMON_SOCKET", null));
        var paths = ProductPaths.FromEnvironment();

        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
        {
            paths.Data.Should().Be(Path.Combine(local, "rook"));
            paths.Cache.Should().Be(Path.Combine(local, "rook", "cache"));
            paths.CliRoot.Should().Be(Path.Combine(local, "Programs", "Rook", "bin"));
            paths.DaemonSocket.Should().Be(
                Path.Combine(local, "rook", "run", "daemon.endpoint"));
        }
        if (!string.IsNullOrWhiteSpace(roaming))
            paths.Config.Should().Be(Path.Combine(roaming, "rook"));
        paths.DaemonSocket.Should().EndWith("daemon.endpoint");
    }

    private sealed class EnvironmentScope : IDisposable
    {
        private readonly IReadOnlyList<(string Name, string? Value)> _previous;

        public EnvironmentScope(params (string Name, string? Value)[] values)
        {
            _previous = values.Select(value =>
                (value.Name, Environment.GetEnvironmentVariable(value.Name))).ToArray();
            foreach (var (name, value) in values)
                Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose()
        {
            foreach (var (name, value) in _previous)
                Environment.SetEnvironmentVariable(name, value);
        }
    }
}
