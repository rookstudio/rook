using System.Diagnostics;
using FluentAssertions;
using Re.Application;
using Re.Application.Operations;

namespace Re.Application.Tests;

/// <summary>The client-side lifecycle over a daemon: start brings a server up through the launcher
/// seam and waits for it to accept, a second start finds it already running, and stop takes it back
/// down. The launcher is faked to serve in-process rather than spawn a binary, so the whole round
/// trip runs over a real Unix domain socket without a child process.</summary>
public sealed class DaemonGatewayTests
{
    [Fact]
    public async Task Start_brings_the_daemon_up_then_a_second_start_finds_it_running()
    {
        await using var rig = new Rig();

        (await rig.Gateway.StartAsync(CancellationToken.None)).Should().Be(DaemonLifecycle.Started);
        (await rig.Gateway.StartAsync(CancellationToken.None))
            .Should().Be(DaemonLifecycle.AlreadyRunning);
        (await rig.Gateway.IsRunningAsync(CancellationToken.None)).Should().BeTrue();

        var status = await rig.Gateway.StatusAsync(CancellationToken.None);
        status.ProtocolVersion.Should().Be(DaemonProtocol.CurrentVersion);
        status.ProtocolCompatible.Should().BeTrue();
        status.DaemonVersion.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task A_request_from_another_protocol_generation_is_refused()
    {
        await using var rig = new Rig();
        await rig.Gateway.StartAsync(CancellationToken.None);

        var frames = new List<DaemonFrame>();
        await foreach (var frame in DaemonClient.SendAsync(
                           rig.SocketPath,
                           new DaemonRequest(DaemonProtocol.Status)
                           {
                               ProtocolVersion = DaemonProtocol.CurrentVersion + 1,
                           },
                           CancellationToken.None)
                       .ConfigureAwait(false))
        {
            frames.Add(frame);
        }

        frames.Should().ContainSingle();
        frames[0].Type.Should().Be(DaemonFrame.Error);
        frames[0].Code.Should().Be(DaemonErrorCode.ProtocolMismatch);
    }

    [Fact]
    public async Task Stop_takes_a_running_daemon_back_down()
    {
        await using var rig = new Rig();
        await rig.Gateway.StartAsync(CancellationToken.None);

        (await rig.Gateway.StopAsync(CancellationToken.None)).Should().Be(DaemonLifecycle.Stopped);
        (await rig.Gateway.IsRunningAsync(CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task Stop_without_a_running_daemon_reports_not_running()
    {
        await using var rig = new Rig();

        (await rig.Gateway.StopAsync(CancellationToken.None)).Should().Be(DaemonLifecycle.NotRunning);
    }

    [Fact]
    public async Task Submitted_work_is_hosted_and_attach_replays_it_to_a_terminal()
    {
        await using var rig = new Rig();
        await rig.Gateway.StartAsync(CancellationToken.None);

        var acked = await Frames(rig.Gateway.SendAsync(
            new DaemonRequest(DaemonProtocol.Submit, Kind: "echo"), CancellationToken.None));
        acked[0].OperationId.Should().Be("echo");

        var attached = await Frames(rig.Gateway.SendAsync(
            new DaemonRequest(DaemonProtocol.Attach, Id: "echo"), CancellationToken.None));
        attached.Should().OnlyContain(frame => frame.Type == DaemonFrame.ProgressKind);
        attached[^1].Progress!.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Attach_first_frame_returns_while_the_operation_is_still_running()
    {
        await using var rig = new Rig();
        await rig.Gateway.StartAsync(CancellationToken.None);
        rig.Host.Submit("slow", "Slow", SlowRun);

        // A machine-mode attach must be one bounded answer. Tailing the live operation instead would
        // never return here, so the wait would time out and fail the test.
        var frame = await rig.Gateway.AttachFirstAsync("slow", CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        frame.Should().NotBeNull();
        frame!.Type.Should().Be(DaemonFrame.ProgressKind);
        frame.Progress!.Status.Should().Be(OperationStatus.Running);
        frame.Progress.Stage.Should().Be("waiting");
    }

    [Fact]
    public async Task Stop_refuses_a_pid_file_that_does_not_match_its_process()
    {
        await using var rig = new Rig();
        // The right pid with a start time that cannot belong to it: the shape a reused pid leaves.
        await File.WriteAllTextAsync(
            rig.PidPath,
            $"{{\"pid\":{Environment.ProcessId},\"startedAtUnixMs\":1,\"uid\":null}}");

        (await rig.Gateway.StopAsync(CancellationToken.None)).Should().Be(DaemonLifecycle.StalePid);

        // Nothing was signalled: the process named by the stale record (this test) is still here.
        Process.GetProcessById(Environment.ProcessId).HasExited.Should().BeFalse();
        (await rig.Gateway.StatusAsync(CancellationToken.None)).PidAlive.Should().BeFalse();
    }

    private static async Task<OperationTerminal> SlowRun(
        IProgress<OperationProgress> progress, CancellationToken ct)
    {
        progress.Report(new OperationProgress(
            "slow", OperationStatus.Running, "waiting", "waiting", 0.1, 0, 0, 0, 0));
        await Task.Delay(Timeout.Infinite, ct);
        return new OperationTerminal(OperationStatus.Succeeded);
    }

    private static async Task<IReadOnlyList<DaemonFrame>> Frames(IAsyncEnumerable<DaemonFrame> stream)
    {
        var frames = new List<DaemonFrame>();
        await foreach (var frame in stream)
            frames.Add(frame);
        return frames;
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly string _socket =
            Path.Combine(Path.GetTempPath(), $"re-gateway-{Guid.NewGuid():N}.sock");
        private readonly FakeLauncher _launcher;

        public Rig()
        {
            PidPath = Path.Combine(Path.GetTempPath(), $"re-gateway-{Guid.NewGuid():N}.pid");
            Host = new OperationSessionHost();
            _launcher = new FakeLauncher(() => new DaemonServer(Host, Resolve)
                .RunAsync(_socket, _cts.Token));
            Gateway = new DaemonGateway(
                _socket,
                PidPath,
                _launcher,
                startTimeout: TimeSpan.FromSeconds(5));
        }

        public DaemonGateway Gateway { get; }

        public string SocketPath => _socket;
        public OperationSessionHost Host { get; }
        public string PidPath { get; }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            Host.Cancel("slow");
            if (_launcher.Serving is { } serving)
            {
                try
                {
                    await serving.WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (TimeoutException)
                {
                    // A stuck serve loop is reported by the next test, not by cleanup.
                }
            }
            _cts.Dispose();
            // Windows refuses to unlink a Unix socket file while its listener still holds it.
            TestDirectory.DeleteFile(_socket);
            TestDirectory.DeleteFile(PidPath);
        }

        // Only the process spawn is faked; the served socket, protocol and session host are real.
        private sealed class FakeLauncher(Func<Task> serve) : IDaemonLauncher
        {
            public Task? Serving { get; private set; }

            public Task<int?> StartAsync(CancellationToken ct)
            {
                Serving = Task.Run(serve);
                return Task.FromResult<int?>(null);
            }
        }

        private static Task<SubmitResolution> Resolve(DaemonRequest request, CancellationToken ct)
        {
            if (request.Kind == "slow")
                return Task.FromResult(SubmitResolution.Accept(
                    new SubmitSpec("slow", "Slow", SlowRun)));
            if (request.Kind != "echo")
                return Task.FromResult(SubmitResolution.Refuse($"unknown kind '{request.Kind}'"));
            return Task.FromResult(SubmitResolution.Accept(
                new SubmitSpec("echo", "Echo", async (progress, token) =>
                {
                    progress.Report(new OperationProgress(
                        "echo", OperationStatus.Running, "prepare", "prepare", 0.5, 0, 0, 0, 0));
                    await Task.Yield();
                    return new OperationTerminal(OperationStatus.Succeeded);
                })));
        }
    }
}
