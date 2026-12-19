using System.Globalization;
using FluentAssertions;
using Re.Cli.App;
using Re.Cli.Commands.Product;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Host;
using Re.Kernel;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;

namespace Re.Cli.Tests;

/// <summary>Cutover wiring guards: the CLI entrypoint owns the typed daemon references and starts
/// the typed daemon server over the shared host runtime; the host and CLI declaration assemblies
/// stay free of the daemon transport.</summary>
public sealed class DaemonCutoverTests
{
    [Fact]
    public void EntrypointReferencesTypedDaemonProjectsAndOtherLayersStayTransportFree()
    {
        var project = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "Re.Cli.App", "Re.Cli.App.csproj"));
        foreach (var name in new[] { "Re.Daemon", "Re.Daemon.Client", "Re.Daemon.Protocol" })
            project.Should().Contain($"..\\{name}\\{name}.csproj");

        var entrypoint = typeof(PlatformComposition).Assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name).ToArray();
        entrypoint.Should().Contain("Re.Daemon")
            .And.Contain("Re.Daemon.Client")
            .And.Contain("Re.Daemon.Protocol");

        var host = typeof(LauncherRuntime).Assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name).ToArray();
        host.Should().NotContain("Re.Daemon")
            .And.NotContain("Re.Daemon.Client")
            .And.NotContain("Re.Daemon.Protocol");

        var cli = typeof(IDaemonOperations).Assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name).ToArray();
        cli.Should().NotContain("Re.Daemon")
            .And.NotContain("Re.Daemon.Client")
            .And.NotContain("Re.Daemon.Protocol");
    }

    [Fact]
    public async Task RunDaemonAsyncStartsTheTypedServerOverTheSharedHostRuntime()
    {
        var root = Directory.CreateTempSubdirectory("rook-daemon-cutover-").FullName;
        var previousModules = Environment.GetEnvironmentVariable("RL_MODULES");
        HostRuntime? runtime = null;
        CancellationTokenSource? cts = null;
        Task<int>? daemonTask = null;
        try
        {
            Environment.SetEnvironmentVariable("RL_MODULES", null);
            var paths = ProductPaths.FromProfileRoot(root);
            Directory.CreateDirectory(paths.UserModules);
            var creation = await HostRuntime.CreateAsync(
                ["--profile", root, "--no-color", "daemon", "run"],
                paths,
                new KernelWorkspace(paths.KernelWorkspace),
                new SqliteAppStore(paths.Store),
                new LauncherHostOptions(),
                configurePlatformPlugins: null,
                allowDevelopmentWithoutInventory: true);
            creation.RecoveryError.Should().BeNull();
            runtime = creation.Runtime
                ?? throw new InvalidOperationException("The host runtime was not created.");
            runtime.Host.InstalledPlugins.Select(plugin => plugin.Id.Value).Should()
                .NotContain("re.cli").And.NotContain("re.daemon");

            cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            daemonTask = PlatformComposition.RunDaemonAsync(runtime, cts.Token);

            var required = DaemonCapabilities.Operations
                | DaemonCapabilities.OperationWatch
                | DaemonCapabilities.DaemonControl
                | DaemonCapabilities.Drain
                | DaemonCapabilities.Reload;
            await using var client = new DaemonClient(new DaemonClientOptions
            {
                Paths = paths.DaemonEndpointInfo,
                ClientId = "re.cli.tests",
                ClientVersion = LauncherIdentity.Version(),
                ModuleContractVersion = ModuleContract.Version.ToString(CultureInfo.InvariantCulture),
                RequiredCapabilities = required,
                AutoStart = false,
                ConnectTimeout = TimeSpan.FromSeconds(1),
                HandshakeTimeout = TimeSpan.FromSeconds(2),
                CallTimeout = TimeSpan.FromSeconds(5),
                AutoStartTimeout = TimeSpan.FromSeconds(2),
                ReconnectAttempts = 1,
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(10),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(20),
            });

            DaemonClientStatus? status = null;
            var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (daemonTask.IsCompleted)
                    break;
                status = await client.GetStatusAsync(cts.Token);
                if (status.Listening && status.Snapshot is not null)
                    break;
                await Task.Delay(50, cts.Token);
            }
            status.Should().NotBeNull();
            status!.Compatible.Should().BeTrue($"the typed endpoint must answer; reason {status.IncompatibleReason}");
            status.Running.Should().BeTrue();
            status.PidAlive.Should().BeTrue();
            status.Pid.Should().Be(Environment.ProcessId);
            var snapshot = status.Snapshot!;
            snapshot.DaemonVersion.Should().Be(LauncherIdentity.Version());
            snapshot.WireVersion.Should().Be(DaemonWire.WireVersion);
            snapshot.ApiMajor.Should().Be(ApplicationApiVersion.Major);
            snapshot.ApiMinor.Should().Be(ApplicationApiVersion.Minor);
            snapshot.ModuleContractVersion.Should().Be(
                ModuleContract.Version.ToString(CultureInfo.InvariantCulture));
            (snapshot.Capabilities & required).Should().Be(required);
            snapshot.CatalogGeneration.Should().NotBeNullOrWhiteSpace();
            snapshot.Pid.Should().Be(Environment.ProcessId);
            File.Exists(paths.DaemonSocket).Should().BeTrue(
                "the typed daemon publishes its endpoint beside the shared runtime layout");

            (await client.StopAsync(graceSeconds: 1, cancelActive: false, cts.Token))
                .Should().Be(DaemonLifecycle.Stopped);
            (await daemonTask.WaitAsync(TimeSpan.FromSeconds(15))).Should().Be(0);
            daemonTask = null;
            var stopped = await client.GetStatusAsync(CancellationToken.None);
            stopped.Listening.Should().BeFalse();
            stopped.Snapshot.Should().BeNull();
        }
        finally
        {
            if (cts is not null)
            {
                try
                {
                    await cts.CancelAsync();
                }
                catch (ObjectDisposedException)
                {
                }
            }
            if (daemonTask is { IsCompleted: false } pending)
            {
                try
                {
                    await pending.WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (Exception exception) when (
                    exception is TimeoutException or OperationCanceledException)
                {
                }
            }
            cts?.Dispose();
            runtime?.Dispose();
            Environment.SetEnvironmentVariable("RL_MODULES", previousModules);
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "rook.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
