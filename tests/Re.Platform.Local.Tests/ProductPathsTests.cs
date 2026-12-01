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

        paths.Data.Should().Be(Path.Combine(root, "data", "relauncher"));
        paths.Config.Should().Be(Path.Combine(root, "config", "relauncher"));
        paths.Cache.Should().Be(Path.Combine(root, "cache", "relauncher"));
        paths.Store.Should().Be(Path.Combine(root, "data", "relauncher", "product.db"));
        paths.KernelWorkspace.Should().Be(
            Path.Combine(root, "data", "relauncher", "kernel"));
        paths.UserModules.Should().Be(
            Path.Combine(root, "data", "relauncher", "user-modules"));
    }

    [Fact]
    public void EnvironmentPathsRespectAnIsolatedHome()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var environment = new EnvironmentScope(
            ("HOME", root),
            ("XDG_DATA_HOME", null),
            ("XDG_CONFIG_HOME", null),
            ("XDG_CACHE_HOME", null));

        var paths = ProductPaths.FromEnvironment();

        paths.Data.Should().Be(Path.Combine(root, ".local", "share", "relauncher"));
        paths.Config.Should().Be(Path.Combine(root, ".config", "relauncher"));
        paths.Cache.Should().Be(Path.Combine(root, ".cache", "relauncher"));
    }

    [Fact]
    public void EmptyOrRelativeXdgVariablesFallBackToHome()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var environment = new EnvironmentScope(
            ("HOME", root),
            ("XDG_DATA_HOME", ""),
            ("XDG_CONFIG_HOME", "relative/config"),
            ("XDG_CACHE_HOME", " "),
            ("XDG_RUNTIME_DIR", "relative/runtime"));

        var paths = ProductPaths.FromEnvironment();

        paths.Data.Should().Be(Path.Combine(root, ".local", "share", "relauncher"));
        paths.Config.Should().Be(Path.Combine(root, ".config", "relauncher"));
        paths.Cache.Should().Be(Path.Combine(root, ".cache", "relauncher"));
        paths.RuntimeRoot.Should().Be(Path.Combine(paths.Data, "run"));
    }

    [Fact]
    public void AnExplicitDaemonSocketOverrideWins()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var environment = new EnvironmentScope(
            ("RELAUNCH_RL_DAEMON_SOCKET", Path.Combine(root, "core.sock")),
            ("XDG_RUNTIME_DIR", null));

        var paths = ProductPaths.FromEnvironment();

        paths.DaemonSocket.Should().Be(Path.Combine(root, "core.sock"));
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
