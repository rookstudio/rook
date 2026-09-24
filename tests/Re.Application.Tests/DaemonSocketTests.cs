using FluentAssertions;
using Re.Application;
using Re.Application.Operations;

namespace Re.Application.Tests;

/// <summary>The transport is a thin skin over the session host: one request per connection, a
/// stream of newline-delimited JSON frames back, and a detach that leaves the operation running so a
/// later connection can re-attach it. These exercise the round trip in one process over a real Unix
/// domain socket.</summary>
public sealed class DaemonSocketTests
{
    [Fact]
    public async Task Submit_acks_the_operation_then_streams_it_to_a_terminal()
    {
        await using var rig = await Rig.StartAsync();

        var frames = await rig.SendAsync(new DaemonRequest(DaemonProtocol.Submit, Kind: "echo"));

        frames[0].Type.Should().Be(DaemonFrame.Ack);
        frames[0].OperationId.Should().Be("echo");
        frames.Skip(1).Select(frame => frame.Progress!.Stage)
            .Should().Equal("prepare", "finish", "finish");
        frames[^1].Progress!.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Attach_replays_a_finished_operation_over_the_wire()
    {
        await using var rig = await Rig.StartAsync();
        await rig.SendAsync(new DaemonRequest(DaemonProtocol.Submit, Kind: "echo"));

        var frames = await rig.SendAsync(new DaemonRequest(DaemonProtocol.Attach, Id: "echo"));

        frames.Should().OnlyContain(frame => frame.Type == DaemonFrame.ProgressKind);
        frames[^1].Progress!.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task List_reports_a_hosted_operation()
    {
        await using var rig = await Rig.StartAsync();
        await rig.SendAsync(new DaemonRequest(DaemonProtocol.Submit, Kind: "echo"));

        var frames = await rig.SendAsync(new DaemonRequest(DaemonProtocol.List));

        var ops = frames.Should().ContainSingle().Which;
        ops.Type.Should().Be(DaemonFrame.OpsKind);
        ops.Ops.Should().ContainSingle().Which.OperationId.Should().Be("echo");
    }

    [Fact]
    public async Task Cancel_of_an_unknown_operation_is_an_error_frame()
    {
        await using var rig = await Rig.StartAsync();

        var frames = await rig.SendAsync(new DaemonRequest(DaemonProtocol.Cancel, Id: "ghost"));

        frames.Should().ContainSingle().Which.Type.Should().Be(DaemonFrame.Error);
    }

    [Fact]
    public async Task An_unresolved_submit_reports_the_resolver_reason()
    {
        await using var rig = await Rig.StartAsync();

        var frames = await rig.SendAsync(new DaemonRequest(DaemonProtocol.Submit, Kind: "nope"));

        var error = frames.Should().ContainSingle().Which;
        error.Type.Should().Be(DaemonFrame.Error);
        error.Message.Should().Contain("nope");
    }

    [Fact]
    public async Task Stop_acks_and_ends_the_serve_loop()
    {
        var rig = await Rig.StartAsync();

        var frames = await rig.SendAsync(new DaemonRequest(DaemonProtocol.Stop));

        frames.Should().ContainSingle().Which.Type.Should().Be(DaemonFrame.Ack);
        await rig.ServeLoop.WaitAsync(TimeSpan.FromSeconds(5));
        await rig.DisposeAsync();
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();

        private Rig(string socket, DaemonServer server)
        {
            Socket = socket;
            ServeLoop = Task.Run(() => server.RunAsync(socket, _cts.Token));
        }

        public string Socket { get; }
        public Task ServeLoop { get; }

        public static async Task<Rig> StartAsync()
        {
            var socket = Path.Combine(Path.GetTempPath(), $"re-daemon-{Guid.NewGuid():N}.sock");
            var host = new OperationSessionHost();
            var rig = new Rig(socket, new DaemonServer(host, Resolve));
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (!await DaemonClient.IsListeningAsync(socket, CancellationToken.None))
            {
                if (DateTimeOffset.UtcNow > deadline)
                    throw new TimeoutException("daemon socket never came up");
                await Task.Delay(10);
            }
            return rig;
        }

        public async Task<IReadOnlyList<DaemonFrame>> SendAsync(DaemonRequest request)
        {
            var frames = new List<DaemonFrame>();
            await foreach (var frame in DaemonClient.SendAsync(Socket, request, _cts.Token))
                frames.Add(frame);
            return frames;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try
            {
                await ServeLoop;
            }
            catch (OperationCanceledException)
            {
                // Expected when the serve loop is torn down by the rig rather than a stop frame.
            }
            _cts.Dispose();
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
                    progress.Report(new OperationProgress(
                        "echo", OperationStatus.Running, "finish", "finish", 0.9, 0, 0, 0, 0));
                    await Task.Yield();
                    return new OperationTerminal(OperationStatus.Succeeded);
                })));
        }
    }
}
