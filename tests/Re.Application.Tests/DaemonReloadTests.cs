using System.Runtime.CompilerServices;
using FluentAssertions;
using Re.Application;
using Re.Application.Operations;

namespace Re.Application.Tests;

/// <summary>A reload hands the daemon over to a fresh generation: the requester sees an
/// acknowledgement without waiting for the socket to close, the daemon stops accepting, and hosted
/// command sessions are allowed to finish instead of being interrupted. A plain stop keeps
/// interrupting them.</summary>
public sealed class DaemonReloadTests
{
    [Fact]
    public async Task Request_reload_sends_the_reload_op_and_returns_on_the_ack_without_waiting_for_close()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DaemonRequest? sent = null;
        var gateway = new DaemonGateway(
            TempSocketPath(),
            TempPidPath(),
            new NoopLauncher(),
            sender: (_, request, ct) =>
            {
                sent = request;
                return AckThenHold(
                    new DaemonFrame(DaemonFrame.Ack, Message: "reloading"), gate.Task, ct);
            });

        // The stream after the ack never ends. A requester that drains it would block here, which is
        // exactly the deadlock a command session hosted by the daemon would hit.
        var reloaded = await gateway.RequestReloadAsync(CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        reloaded.Should().BeTrue();
        sent!.Op.Should().Be(DaemonProtocol.Reload);
    }

    [Fact]
    public async Task Request_reload_returns_false_when_no_daemon_is_listening()
    {
        var gateway = new DaemonGateway(TempSocketPath(), TempPidPath(), new NoopLauncher());

        var reloaded = await gateway.RequestReloadAsync(CancellationToken.None);

        reloaded.Should().BeFalse();
    }

    [Fact]
    public async Task Request_reload_returns_false_when_the_daemon_replies_with_an_error()
    {
        var gateway = new DaemonGateway(
            TempSocketPath(),
            TempPidPath(),
            new NoopLauncher(),
            sender: (_, _, _) => ErrorOnly(
                new DaemonFrame(
                    DaemonFrame.Error,
                    Message: "cannot reload",
                    Code: DaemonErrorCode.Unsupported)));

        var reloaded = await gateway.RequestReloadAsync(CancellationToken.None);

        reloaded.Should().BeFalse();
    }

    [Fact]
    public async Task Reload_acknowledges_marks_the_server_then_ends_the_serve_loop()
    {
        var socket = TempSocketPath();
        var server = new DaemonServer(new OperationSessionHost(), Resolve);
        using var cts = new CancellationTokenSource();
        var serving = Task.Run(() => server.RunAsync(socket, cts.Token));
        try
        {
            await WaitListeningAsync(socket);

            var frames = new List<DaemonFrame>();
            await foreach (var frame in DaemonClient.SendAsync(
                socket, new DaemonRequest(DaemonProtocol.Reload), CancellationToken.None))
                frames.Add(frame);

            frames.Should().ContainSingle().Which.Type.Should().Be(DaemonFrame.Ack);
            await serving.WaitAsync(TimeSpan.FromSeconds(5));
            server.ReloadRequested.Should().BeTrue();
            File.Exists(socket).Should().BeFalse();
        }
        finally
        {
            cts.Cancel();
            await serving;
            if (File.Exists(socket))
                File.Delete(socket);
        }
    }

    [Fact]
    public async Task Reload_lets_a_hosted_command_finish_instead_of_interrupting_it()
    {
        var directory = NewDirectory();
        var gate = Path.Combine(directory, "finish");
        var executable = await WriteScriptAsync(
            directory,
            "#!/bin/sh\n"
            // Hold the session open until the test releases it, so the reload is guaranteed to
            // find a live command and the drain (not an interrupt) is what ends it.
            + $"while [ ! -f '{gate}' ]; do sleep 0.02; done\n"
            + "printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n");
        await using var commands = new CommandSessionHost(executable, new OperationEventHub());
        var socket = Path.Combine(directory, "daemon.sock");
        var server = new DaemonServer(new OperationSessionHost(), Resolve, commands: commands);
        using var cts = new CancellationTokenSource();
        commands.Start("command-reload", ["fake"], TimeSpan.FromSeconds(30));
        var serving = Task.Run(() => server.RunAsync(socket, cts.Token));
        try
        {
            await WaitListeningAsync(socket);

            var frames = new List<DaemonFrame>();
            await foreach (var frame in DaemonClient.SendAsync(
                socket, new DaemonRequest(DaemonProtocol.Reload), CancellationToken.None))
                frames.Add(frame);
            frames.Should().ContainSingle().Which.Type.Should().Be(DaemonFrame.Ack);
            commands.Snapshot("command-reload")!.Status.Should().Be(OperationStatus.Running);

            // Cleanup waits for the session, so the serve loop only ends once the command finished.
            await File.WriteAllTextAsync(gate, string.Empty);
            await serving.WaitAsync(TimeSpan.FromSeconds(5));
            server.ReloadRequested.Should().BeTrue();
            commands.Snapshot("command-reload")!.Status.Should().Be(OperationStatus.Succeeded);
        }
        finally
        {
            cts.Cancel();
            // Release the child even when an assertion failed before the release step, so cleanup
            // does not sit in the reload drain for its full grace period.
            if (!File.Exists(gate))
                await File.WriteAllTextAsync(gate, string.Empty);
            await serving;
            commands.Cancel("command-reload");
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Reload_waits_for_a_one_shot_command_and_does_not_cancel_it()
    {
        var directory = NewDirectory();
        var started = Path.Combine(directory, "started");
        var release = Path.Combine(directory, "release");
        var executable = await WriteScriptAsync(
            directory,
            "#!/bin/sh\n"
            + $"printf started > '{started}'\n"
            + $"while [ ! -f '{release}' ]; do sleep 0.02; done\n"
            + "printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n");
        await using var commands = new CommandSessionHost(executable, new OperationEventHub());
        var socket = Path.Combine(directory, "daemon.sock");
        var server = new DaemonServer(new OperationSessionHost(), Resolve, commands: commands);
        using var cts = new CancellationTokenSource();
        var serving = Task.Run(() => server.RunAsync(socket, cts.Token));
        try
        {
            await WaitListeningAsync(socket);
            var oneShot = Task.Run(async () =>
            {
                var frames = new List<DaemonFrame>();
                await foreach (var frame in DaemonClient.SendAsync(
                    socket,
                    new DaemonRequest(DaemonProtocol.Command, Argv: ["fake"], Wait: true),
                    CancellationToken.None))
                {
                    frames.Add(frame);
                }
                return frames;
            });

            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (!File.Exists(started))
            {
                if (DateTimeOffset.UtcNow > deadline)
                    throw new TimeoutException("one-shot command never started");
                await Task.Delay(10);
            }

            var frames = new List<DaemonFrame>();
            await foreach (var frame in DaemonClient.SendAsync(
                socket, new DaemonRequest(DaemonProtocol.Reload), CancellationToken.None))
                frames.Add(frame);
            frames.Should().ContainSingle().Which.Type.Should().Be(DaemonFrame.Ack);

            // The reload drain must wait for this child rather than cancelling it with the
            // server's stopping token.
            await Task.Delay(100);
            serving.IsCompleted.Should().BeFalse();
            await File.WriteAllTextAsync(release, string.Empty);

            var result = await oneShot.WaitAsync(TimeSpan.FromSeconds(5));
            result.Should().Contain(frame =>
                frame.Type == DaemonFrame.ResultKind && frame.Command!.Succeeded);
            await serving.WaitAsync(TimeSpan.FromSeconds(5));
            server.ReloadRequested.Should().BeTrue();
        }
        finally
        {
            cts.Cancel();
            if (!File.Exists(release))
                await File.WriteAllTextAsync(release, string.Empty);
            await serving;
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Stop_still_interrupts_a_hosted_command_and_marks_it_failed()
    {
        var directory = NewDirectory();
        var executable = await WriteScriptAsync(directory, "#!/bin/sh\nsleep 30\n");
        await using var commands = new CommandSessionHost(executable, new OperationEventHub());
        var socket = Path.Combine(directory, "daemon.sock");
        var server = new DaemonServer(new OperationSessionHost(), Resolve, commands: commands);
        using var cts = new CancellationTokenSource();
        commands.Start("command-stop", ["sleep"], TimeSpan.FromSeconds(60));
        var serving = Task.Run(() => server.RunAsync(socket, cts.Token));
        try
        {
            await WaitListeningAsync(socket);

            var frames = new List<DaemonFrame>();
            await foreach (var frame in DaemonClient.SendAsync(
                socket, new DaemonRequest(DaemonProtocol.Stop), CancellationToken.None))
                frames.Add(frame);
            frames.Should().ContainSingle().Which.Type.Should().Be(DaemonFrame.Ack);

            await serving.WaitAsync(TimeSpan.FromSeconds(5));
            server.ReloadRequested.Should().BeFalse();
            var stopped = commands.Snapshot("command-stop")!;
            stopped.Status.Should().Be(OperationStatus.Failed);
        }
        finally
        {
            cts.Cancel();
            await serving;
            commands.Cancel("command-stop");
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Operation_idle_times_out_without_cancelling_and_returns_true_once_the_work_ends()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = new OperationSessionHost();
        operations.Submit("operation-idle", "Idle probe", async (_, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return new OperationTerminal(OperationStatus.Succeeded);
        });

        (await operations.WaitForIdleAsync(TimeSpan.Zero)).Should().BeFalse();
        gate.SetResult();
        (await operations.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
    }

    [Fact]
    public async Task Wait_for_idle_times_out_without_killing_and_returns_true_once_the_session_ends()
    {
        var directory = NewDirectory();
        var executable = await WriteScriptAsync(
            directory,
            "#!/bin/sh\n"
            + "sleep 0.5\n"
            + "printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n");
        await using var commands = new CommandSessionHost(executable, new OperationEventHub());
        commands.Start("command-idle", ["fake"], TimeSpan.FromSeconds(10));
        try
        {
            (await commands.WaitForIdleAsync(TimeSpan.Zero)).Should().BeFalse();
            commands.Snapshot("command-idle")!.Status.Should().Be(OperationStatus.Running);

            (await commands.WaitForIdleAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
            commands.Snapshot("command-idle")!.Status.Should()
                .Be(OperationStatus.Succeeded);
        }
        finally
        {
            commands.Cancel("command-idle");
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static string TempSocketPath() =>
        Path.Combine(Path.GetTempPath(), $"re-reload-{Guid.NewGuid():N}.sock");

    private static string TempPidPath() =>
        Path.Combine(Path.GetTempPath(), $"re-reload-{Guid.NewGuid():N}.pid");

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"re-reload-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task<string> WriteScriptAsync(string directory, string script)
    {
        var executable = Path.Combine(directory, "rl");
        await File.WriteAllTextAsync(executable, script);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(
                executable,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return executable;
    }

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

    private static async IAsyncEnumerable<DaemonFrame> AckThenHold(
        DaemonFrame frame, Task hold, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return frame;
        await hold.WaitAsync(ct);
    }

    private static async IAsyncEnumerable<DaemonFrame> ErrorOnly(DaemonFrame frame)
    {
        yield return frame;
        await Task.CompletedTask;
    }

    private static Task<SubmitResolution> Resolve(DaemonRequest request, CancellationToken ct) =>
        Task.FromResult(request.Kind == "echo"
            ? SubmitResolution.Accept(new SubmitSpec("echo", "Echo", (_, _) =>
                Task.FromResult(new OperationTerminal(OperationStatus.Succeeded))))
            : SubmitResolution.Refuse($"unknown kind '{request.Kind}'"));

    private sealed class NoopLauncher : IDaemonLauncher
    {
        public Task<int?> StartAsync(CancellationToken ct) => Task.FromResult<int?>(null);
    }
}
