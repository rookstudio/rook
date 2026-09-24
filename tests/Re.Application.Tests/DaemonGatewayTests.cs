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

        public Rig()
        {
            var pid = Path.Combine(Path.GetTempPath(), $"re-gateway-{Guid.NewGuid():N}.pid");
            Gateway = new DaemonGateway(
                _socket,
                pid,
                new FakeLauncher(() => new DaemonServer(new OperationSessionHost(), Resolve)
                    .RunAsync(_socket, _cts.Token)),
                startTimeout: TimeSpan.FromSeconds(5));
        }

        public DaemonGateway Gateway { get; }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _cts.Dispose();
            if (File.Exists(_socket))
                File.Delete(_socket);
            await Task.CompletedTask;
        }

        // Only the process spawn is faked; the served socket, protocol and session host are real.
        private sealed class FakeLauncher(Func<Task> serve) : IDaemonLauncher
        {
            public Task<int?> StartAsync(CancellationToken ct)
            {
                _ = Task.Run(serve);
                return Task.FromResult<int?>(null);
            }
        }

        private static Task<SubmitResolution> Resolve(DaemonRequest request, CancellationToken ct)
        {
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
