using System.Collections.Concurrent;
using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Tests.Client;

public sealed class LauncherAndStatusTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Status_reports_not_listening_and_local_pid_identity()
    {
        await using var daemon = new TestDaemon();
        daemon.Accepting = false;
        await using var client = daemon.CreateClient();

        var status = await client.GetStatusAsync().WaitAsync(Timeout);
        status.Listening.Should().BeFalse();
        status.Pid.Should().BeNull();
        status.PidAlive.Should().BeFalse();
        status.Snapshot.Should().BeNull();
        status.IncompatibleReason.Should().BeNull();
        status.Endpoint.Should().Be(daemon.Paths.Endpoint);

        DaemonPidFile.Write(
            daemon.Paths.PidFile,
            new DaemonPidRecord(Environment.ProcessId, 1, null));
        var withPid = await client.GetStatusAsync().WaitAsync(Timeout);
        withPid.Listening.Should().BeFalse();
        withPid.Pid.Should().Be(Environment.ProcessId);
        withPid.PidAlive.Should().BeFalse("a reused pid with a different start time is stale");

        DaemonPidFile.WriteCurrent(daemon.Paths.PidFile);
        var live = await client.GetStatusAsync().WaitAsync(Timeout);
        live.Listening.Should().BeFalse();
        live.Pid.Should().Be(Environment.ProcessId);
        live.PidAlive.Should().BeTrue();
    }

    [Fact]
    public async Task Status_reports_pre_typed_endpoint_as_listening_incompatible()
    {
        await using var daemon = new TestDaemon();
        daemon.HelloInterceptor = async (connection, hello, ct) =>
        {
            await connection.WriteRawAsync(
                System.Text.Encoding.UTF8.GetBytes("{\"type\":\"hello\"}\n"), ct);
            connection.Close();
        };
        await using var client = daemon.CreateClient();

        var status = await client.GetStatusAsync().WaitAsync(Timeout);

        status.Listening.Should().BeTrue();
        status.Compatible.Should().BeFalse();
        status.IncompatibleReason.Should().Be(DaemonErrorCodes.RestartRequired);
        status.Snapshot.Should().BeNull();
    }

    [Fact]
    public async Task Start_returns_already_running_without_spawning()
    {
        await using var daemon = new TestDaemon();
        var launcher = new FakeLauncher(_ => Task.FromResult<int?>(99));
        var options = daemon.CreateOptions() with { Launcher = launcher };
        await using var client = new DaemonClient(options);

        var result = await client.StartAsync().WaitAsync(Timeout);

        result.Should().Be(DaemonLifecycle.AlreadyRunning);
        launcher.Count.Should().Be(0);
    }

    [Fact]
    public async Task Concurrent_start_is_single_flight_and_spawns_once()
    {
        await using var daemon = new TestDaemon { Accepting = false };
        var launcher = new FakeLauncher(async ct =>
        {
            await Task.Delay(20, ct);
            daemon.Accepting = true;
            return 42;
        });
        var options = daemon.CreateOptions() with { Launcher = launcher };
        await using var client = new DaemonClient(options);

        var first = client.StartAsync();
        var second = client.StartAsync();
        var results = await Task.WhenAll(first, second).WaitAsync(Timeout);

        results.Should().Contain(DaemonLifecycle.Started);
        results.Should().Contain(DaemonLifecycle.AlreadyRunning);
        launcher.Count.Should().Be(1);
    }

    [Fact]
    public async Task Start_returns_start_timed_out_when_launcher_never_publishes_endpoint()
    {
        await using var daemon = new TestDaemon { Accepting = false };
        var launcher = new FakeLauncher(_ => Task.FromResult<int?>(null));
        var options = daemon.CreateOptions() with
        {
            Launcher = launcher,
            AutoStartTimeout = TimeSpan.FromMilliseconds(100),
        };
        await using var client = new DaemonClient(options);

        var result = await client.StartAsync().WaitAsync(Timeout);

        result.Should().Be(DaemonLifecycle.StartTimedOut);
        launcher.Count.Should().Be(1);
    }

    [Fact]
    public async Task Ensure_running_spawns_at_most_once_per_client_lifecycle()
    {
        await using var daemon = new TestDaemon { Accepting = false };
        var launcher = new FakeLauncher(_ => Task.FromResult<int?>(null));
        var options = daemon.CreateOptions() with
        {
            Launcher = launcher,
            AutoStartTimeout = TimeSpan.FromMilliseconds(100),
        };
        await using var client = new DaemonClient(options);

        var first = await client.EnsureRunningAsync().WaitAsync(Timeout);
        var second = await client.EnsureRunningAsync().WaitAsync(Timeout);

        first.Should().Be(DaemonLifecycle.StartTimedOut);
        second.Should().Be(DaemonLifecycle.NotRunning);
        launcher.Count.Should().Be(1);
    }

    [Fact]
    public async Task Auto_start_spawns_once_and_never_respawns_per_operation()
    {
        await using var daemon = new TestDaemon { Accepting = false };
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is GetSettingsCall)
            {
                await connection.SendReplyAsync(
                    correlation, ClientTestData.SettingsReply(), ct);
            }
        };
        var launcher = new FakeLauncher(_ =>
        {
            daemon.Accepting = true;
            return Task.FromResult<int?>(77);
        });
        var options = daemon.CreateOptions() with
        {
            Launcher = launcher,
            AutoStart = true,
            ReconnectAttempts = 1,
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(1),
        };
        await using var client = new DaemonClient(options);

        var first = await client.GetSettingsAsync().WaitAsync(Timeout);
        var second = await client.GetSettingsAsync().WaitAsync(Timeout);
        first.CatalogGeneration.Should().Be("catalog-1");
        second.CatalogGeneration.Should().Be("catalog-1");
        launcher.Count.Should().Be(1);

        daemon.Accepting = false;
        daemon.CloseAllConnections();
        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync());
        error.Error.Code.Should().Be(DaemonErrorCodes.Unavailable);
        launcher.Count.Should().Be(1, "autostart must not spawn per operation");
    }

    [Fact]
    public async Task Stop_returns_not_running_when_endpoint_and_pid_are_absent()
    {
        await using var daemon = new TestDaemon { Accepting = false };
        await using var client = daemon.CreateClient();

        var result = await client.StopAsync().WaitAsync(Timeout);

        result.Should().Be(DaemonLifecycle.NotRunning);
    }

    [Fact]
    public async Task Stop_refuses_to_signal_a_stale_pid_record()
    {
        await using var daemon = new TestDaemon { Accepting = false };
        DaemonPidFile.Write(
            daemon.Paths.PidFile,
            new DaemonPidRecord(Environment.ProcessId, 1, null));
        await using var client = daemon.CreateClient();

        var result = await client.StopAsync().WaitAsync(Timeout);

        result.Should().Be(DaemonLifecycle.StalePid);
    }

    [Fact]
    public async Task Stop_reports_restart_required_for_pre_typed_endpoint_without_pid_record()
    {
        await using var daemon = new TestDaemon();
        daemon.HelloInterceptor = async (connection, hello, ct) =>
        {
            await connection.WriteRawAsync(
                System.Text.Encoding.UTF8.GetBytes("{\"type\":\"hello\"}\n"), ct);
            connection.Close();
        };
        await using var client = daemon.CreateClient();

        var result = await client.StopAsync().WaitAsync(Timeout);

        result.Should().Be(DaemonLifecycle.RestartRequired);
    }

    [Fact]
    public async Task Stop_sends_typed_stop_call_and_returns_stopped_when_endpoint_closes()
    {
        await using var daemon = new TestDaemon();
        var stopCalls = new ConcurrentQueue<StopCall>();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is StopCall stop)
            {
                stopCalls.Enqueue(stop);
                await connection.SendReplyAsync(
                    correlation, new StopReply(true), ct);
                daemon.Accepting = false;
            }
        };
        await using var client = daemon.CreateClient();

        var result = await client.StopAsync(graceSeconds: 7, cancelActive: true)
            .WaitAsync(Timeout);

        result.Should().Be(DaemonLifecycle.Stopped);
        var call = stopCalls.Should().ContainSingle().Subject;
        call.GraceSeconds.Should().Be(7);
        call.CancelActive.Should().BeTrue();
    }

    [Fact]
    public void Unix_detach_command_quotes_paths_and_redirects_stdin_and_log()
    {
        var command = DaemonProcessLauncher.BuildDetachCommand(
            "/opt/rook app/rook's",
            "/tmp/log dir/daemon.log",
            "portable root's",
            null,
            "/usr/bin/setsid tool");

        command.Should().Be(
            "exec '/usr/bin/setsid tool' '/opt/rook app/rook'\\''s' "
            + "--root 'portable root'\\''s' daemon run </dev/null "
            + ">>'/tmp/log dir/daemon.log' 2>&1");
        DaemonProcessLauncher.BuildDetachCommand(
                "/bin/rook",
                "/dev/null",
                "portable",
                "profile",
                null)
            .Should().Be(
                "exec '/bin/rook' --profile 'profile' daemon run </dev/null >>'/dev/null' 2>&1");
    }

    [Fact]
    public void Unix_start_info_uses_sh_exec_detach_and_creates_the_log_directory()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-daemon-unix-launch-" + Guid.NewGuid().ToString("N"));
        try
        {
            var log = Path.Combine(root, "logs", "daemon.log");
            var start = DaemonProcessLauncher.BuildUnixStartInfo(
                "/opt/rook app/rook", log, "portable root", null);

            start.FileName.Should().Be("/bin/sh");
            start.UseShellExecute.Should().BeFalse();
            start.CreateNoWindow.Should().BeTrue();
            start.RedirectStandardInput.Should().BeFalse();
            start.ArgumentList.Should().HaveCount(2);
            start.ArgumentList[0].Should().Be("-c");
            var command = start.ArgumentList[1];
            command.Should().StartWith("exec ");
            command.Should().Contain("'/opt/rook app/rook'");
            command.Should().Contain("--root 'portable root'");
            command.Should().Contain(" daemon run </dev/null >>");
            command.Should().Contain(Path.GetFullPath(log));
            command.Should().EndWith(" 2>&1");
            start.WorkingDirectory.Should().Be(Path.GetDirectoryName(Path.GetFullPath(log)));
            Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(log))).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Windows_start_info_redirects_stdin_to_nul_and_quotes_root_and_log()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-daemon-windows-launch-" + Guid.NewGuid().ToString("N"));
        try
        {
            var log = Path.Combine(root, "logs", "daemon.log");
            var start = DaemonProcessLauncher.BuildWindowsStartInfo(
                @"C:\Program Files\Rook\rook.exe",
                log,
                null,
                @"C:\Users\Test User\profile");

            start.UseShellExecute.Should().BeFalse();
            start.CreateNoWindow.Should().BeTrue();
            start.RedirectStandardInput.Should().BeFalse();
            start.Arguments.Should().Contain(@"C:\Program Files\Rook\rook.exe");
            start.Arguments.Should().Contain(@"--profile ""C:\Users\Test User\profile""");
            start.Arguments.Should().Contain(" daemon run <NUL >>\"");
            start.Arguments.Should().Contain(Path.GetFullPath(log));
            start.Arguments.Should().EndWith(" 2>&1\"");

            var noLog = DaemonProcessLauncher.BuildWindowsStartInfo(
                "rook.exe", null, "portable root", null);
            noLog.Arguments.Should().Contain(
                "--root \"portable root\" daemon run <NUL >>\"NUL\" 2>&1\"");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FakeLauncher : IDaemonProcessLauncher
    {
        private readonly Func<CancellationToken, Task<int?>> _start;
        private int _count;

        internal FakeLauncher(Func<CancellationToken, Task<int?>> start)
        {
            _start = start;
        }

        internal int Count => Volatile.Read(ref _count);

        public Task<int?> StartAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _count);
            return _start(ct);
        }
    }
}
