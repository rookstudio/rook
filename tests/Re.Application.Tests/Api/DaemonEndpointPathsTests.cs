using FluentAssertions;
using Re.Product;

namespace Re.Application.Tests.Api;

public sealed class DaemonEndpointPathsTests
{
    [Fact]
    public void Unix_paths_follow_xdg_runtime_data_home_precedence()
    {
        var runtime = DaemonEndpointPaths.Resolve(
            windows: false,
            profileRoot: null,
            portableRoot: null,
            socketOverride: null,
            xdgRuntimeDir: "/run/user/1000",
            xdgDataHome: "/home/user/.local/share",
            home: "/home/user",
            localAppData: null);
        runtime.RuntimeRoot.Should().Be("/run/user/1000/rook");
        runtime.Endpoint.Should().Be("/run/user/1000/rook/daemon.sock");
        runtime.TokenFile.Should().Be("/run/user/1000/rook/daemon.token");
        runtime.PidFile.Should().Be("/run/user/1000/rook/daemon.pid");
        runtime.LockFile.Should().Be("/run/user/1000/rook/daemon.sock.lock");
        runtime.UsesLoopbackRecord.Should().BeFalse();

        var dataOnly = DaemonEndpointPaths.Resolve(
            windows: false,
            profileRoot: null,
            portableRoot: null,
            socketOverride: null,
            xdgRuntimeDir: null,
            xdgDataHome: "/data/root",
            home: "/home/user",
            localAppData: null);
        dataOnly.RuntimeRoot.Should().Be("/data/root/rook/run");
        dataOnly.Endpoint.Should().Be("/data/root/rook/run/daemon.sock");

        var homeFallback = DaemonEndpointPaths.Resolve(
            windows: false,
            profileRoot: null,
            portableRoot: null,
            socketOverride: null,
            xdgRuntimeDir: "relative-ignored",
            xdgDataHome: "relative-ignored",
            home: "/home/user",
            localAppData: null);
        homeFallback.RuntimeRoot.Should().Be("/home/user/.local/share/rook/run");
        homeFallback.Endpoint.Should().Be("/home/user/.local/share/rook/run/daemon.sock");
    }

    [Fact]
    public void Windows_paths_use_local_app_data_never_roaming()
    {
        var paths = DaemonEndpointPaths.Resolve(
            windows: true,
            profileRoot: null,
            portableRoot: null,
            socketOverride: null,
            xdgRuntimeDir: null,
            xdgDataHome: null,
            home: @"C:\Users\user",
            localAppData: @"D:\Local\Rook");
        paths.UsesLoopbackRecord.Should().BeTrue();
        paths.RuntimeRoot.Should().Be(@"D:\Local\Rook\rook\run");
        paths.Endpoint.Should().Be(@"D:\Local\Rook\rook\run\daemon.endpoint");
        paths.TokenFile.Should().BeNull("the Windows endpoint record embeds the per-run token");
        paths.PidFile.Should().Be(@"D:\Local\Rook\rook\run\daemon.pid");
        paths.LockFile.Should().Be(paths.Endpoint + ".lock");

        var fallback = DaemonEndpointPaths.Resolve(
            windows: true,
            profileRoot: null,
            portableRoot: null,
            socketOverride: null,
            xdgRuntimeDir: null,
            xdgDataHome: null,
            home: @"C:\Users\user",
            localAppData: null);
        fallback.Endpoint.Should().Be(
            @"C:\Users\user\AppData\Local\rook\run\daemon.endpoint");
    }

    [Fact]
    public void Explicit_roots_ignore_ambient_override_and_use_the_root_runtime_directory()
    {
        var profile = DaemonEndpointPaths.Resolve(
            windows: false,
            profileRoot: "/tmp/profile",
            portableRoot: null,
            socketOverride: "/tmp/ambient.sock",
            xdgRuntimeDir: "/run/user/1",
            xdgDataHome: null,
            home: "/home/user",
            localAppData: null);
        profile.RuntimeRoot.Should().Be("/tmp/profile/run/rook");
        profile.Endpoint.Should().Be("/tmp/profile/run/rook/daemon.sock");

        var portable = DaemonEndpointPaths.Resolve(
            windows: false,
            profileRoot: null,
            portableRoot: "/tmp/portable",
            socketOverride: "/tmp/ambient.sock",
            xdgRuntimeDir: "/run/user/1",
            xdgDataHome: null,
            home: "/home/user",
            localAppData: null);
        portable.RuntimeRoot.Should().Be("/tmp/portable/run/rook");
        portable.Endpoint.Should().Be("/tmp/portable/run/rook/daemon.sock");

        var overridden = DaemonEndpointPaths.Resolve(
            windows: false,
            profileRoot: null,
            portableRoot: null,
            socketOverride: "/tmp/custom/daemon.sock",
            xdgRuntimeDir: "/run/user/1",
            xdgDataHome: null,
            home: "/home/user",
            localAppData: null);
        overridden.RuntimeRoot.Should().Be("/tmp/custom");
        overridden.Endpoint.Should().Be("/tmp/custom/daemon.sock");
        overridden.TokenFile.Should().Be("/tmp/custom/daemon.token");
    }

    [Fact]
    public void Environment_resolution_reads_profile_and_override_variables()
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [DaemonEndpointPaths.SocketOverrideVariable] = "/tmp/override.sock",
            ["XDG_RUNTIME_DIR"] = "/run/user/2",
            ["HOME"] = "/home/user",
        };
        var paths = DaemonEndpointPaths.ResolveFromEnvironment(
            windows: false,
            readEnvironment: key => values.GetValueOrDefault(key));
        paths.Endpoint.Should().Be("/tmp/override.sock");

        values[DaemonEndpointPaths.ProfileRootVariable] = "/tmp/profile";
        var profiled = DaemonEndpointPaths.ResolveFromEnvironment(
            windows: false,
            readEnvironment: key => values.GetValueOrDefault(key));
        profiled.RuntimeRoot.Should().Be("/tmp/profile/run/rook");
        profiled.Endpoint.Should().Be("/tmp/profile/run/rook/daemon.sock");
    }
}
