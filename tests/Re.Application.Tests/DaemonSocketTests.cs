using System.Diagnostics;
using System.Text;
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

    [Fact]
    public async Task Bounded_reader_refuses_an_oversized_line()
    {
        using var stream = new MemoryStream(
            Encoding.UTF8.GetBytes(new string('a', 100) + "\nnext\n"));
        using var inner = new StreamReader(stream);
        var reader = new DaemonProtocol.BoundedLineReader(inner, 64);

        var act = async () => await reader.ReadLineAsync(CancellationToken.None);

        await act.Should().ThrowAsync<InvalidDataException>();
    }

    [Fact]
    public async Task Bounded_reader_preserves_lines_after_the_first()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("first\r\nsecond\n"));
        using var inner = new StreamReader(stream);
        var reader = new DaemonProtocol.BoundedLineReader(inner, 64);

        (await reader.ReadLineAsync(CancellationToken.None)).Should().Be("first");
        (await reader.ReadLineAsync(CancellationToken.None)).Should().Be("second");
        (await reader.ReadLineAsync(CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public void A_second_startup_lease_is_refused_until_the_first_is_released()
    {
        var socket = TempSocketPath();

        using var first = DaemonStartupLock.TryAcquire(socket, out var firstError);
        first.Should().NotBeNull(firstError);

        var second = DaemonStartupLock.TryAcquire(socket, out var secondError);
        second.Should().BeNull();
        secondError.Should().Contain("starting or running");

        first!.Dispose();
        using var third = DaemonStartupLock.TryAcquire(socket, out var thirdError);
        third.Should().NotBeNull(thirdError);
    }

    [Fact]
    public async Task A_second_daemon_refuses_a_live_socket_and_leaves_it_serving()
    {
        var socket = TempSocketPath();
        using var cts = new CancellationTokenSource();
        var serving = Task.Run(() => new DaemonServer(new OperationSessionHost(), Resolve)
            .RunAsync(socket, cts.Token));
        try
        {
            await WaitListeningAsync(socket);

            var second = new DaemonServer(new OperationSessionHost(), Resolve);
            Func<Task> start = () => second.RunAsync(socket, CancellationToken.None);
            (await start.Should().ThrowAsync<DaemonAlreadyRunningException>())
                .Which.SocketPath.Should().Be(socket);

            // The refusal must not have deleted the live daemon's socket.
            (await DaemonClient.IsListeningAsync(socket, CancellationToken.None)).Should().BeTrue();
            var frames = new List<DaemonFrame>();
            await foreach (var frame in DaemonClient.SendAsync(
                socket, new DaemonRequest(DaemonProtocol.Status), CancellationToken.None))
            {
                frames.Add(frame);
            }
            frames.Should().ContainSingle().Which.Type.Should().Be(DaemonFrame.Ack);
        }
        finally
        {
            cts.Cancel();
            await serving;
            if (File.Exists(socket))
                TestDirectory.DeleteFile(socket);
        }
    }

    [Fact]
    public async Task A_stale_socket_path_is_replaced_by_a_new_daemon()
    {
        var socket = TempSocketPath();
        // A crashed daemon leaves its socket path behind with no listener. (.NET unlinks a socket it
        // disposes, so the leftover is written as a plain file: the server's stale-path handling —
        // probe, see no listener, remove, bind — is the same code path either way.)
        await File.WriteAllTextAsync(socket, string.Empty);
        (await DaemonClient.IsListeningAsync(socket, CancellationToken.None)).Should().BeFalse();

        using var cts = new CancellationTokenSource();
        var serving = Task.Run(() => new DaemonServer(new OperationSessionHost(), Resolve)
            .RunAsync(socket, cts.Token));
        try
        {
            await WaitListeningAsync(socket);
            (await DaemonClient.IsListeningAsync(socket, CancellationToken.None)).Should().BeTrue();
        }
        finally
        {
            cts.Cancel();
            await serving;
            if (File.Exists(socket))
                TestDirectory.DeleteFile(socket);
        }
    }

    [Fact]
    public async Task A_second_daemon_refuses_a_pid_record_that_still_identifies_a_live_process()
    {
        var socket = TempSocketPath();
        var pidPath = TempPidPath();
        var fixture = Path.Combine(Path.GetTempPath(), $"re-socket-{Guid.NewGuid():N}");
        var executable = TestProcess.Executable(fixture, "sleep 30000");
        using var sleeper = Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
        })!;
        try
        {
            // A live daemon's record: its socket path is gone (removed), but the process identity in
            // the pid file still matches, so a second start must refuse rather than take over.
            var started =
                new DateTimeOffset(sleeper.StartTime.ToUniversalTime()).ToUnixTimeMilliseconds();
            await File.WriteAllTextAsync(
                pidPath,
                $"{{\"pid\":{sleeper.Id},\"startedAtUnixMs\":{started},\"uid\":null}}");

            var second = new DaemonServer(new OperationSessionHost(), Resolve);
            Func<Task> start = () => second.RunAsync(socket, CancellationToken.None, pidPath);
            var refusal = await start.Should().ThrowAsync<DaemonAlreadyRunningException>();

            refusal.Which.Message.Should().Contain(sleeper.Id.ToString());
            sleeper.HasExited.Should().BeFalse();
            File.Exists(pidPath).Should().BeTrue();
        }
        finally
        {
            if (!sleeper.HasExited)
                sleeper.Kill();
            await sleeper.WaitForExitAsync();
            if (File.Exists(pidPath))
                File.Delete(pidPath);
            if (File.Exists(socket))
                TestDirectory.DeleteFile(socket);
            TestDirectory.Delete(fixture);
        }
    }

    private static string TempSocketPath() =>
        Path.Combine(Path.GetTempPath(), $"re-daemon-{Guid.NewGuid():N}.sock");

    private static string TempPidPath() =>
        Path.Combine(Path.GetTempPath(), $"re-daemon-{Guid.NewGuid():N}.pid");

    private static async Task WaitListeningAsync(string socket)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!await DaemonClient.IsListeningAsync(socket, CancellationToken.None))
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException("daemon socket never came up");
            await Task.Delay(10);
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
                progress.Report(new OperationProgress(
                    "echo", OperationStatus.Running, "finish", "finish", 0.9, 0, 0, 0, 0));
                await Task.Yield();
                return new OperationTerminal(OperationStatus.Succeeded);
            })));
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
            await WaitListeningAsync(socket);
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
    }
}
