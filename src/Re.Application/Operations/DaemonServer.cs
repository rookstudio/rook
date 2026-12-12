using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Re.Application.Operations;

/// <summary>Thrown when a daemon would have to displace one already alive on the same socket. The
/// live daemon's socket and pid file are left untouched; the caller reports the refusal instead of
/// taking over the endpoint.</summary>
public sealed class DaemonAlreadyRunningException : Exception
{
    /// <summary>Creates the refusal for <paramref name="socketPath"/>, optionally naming the pid of
    /// the daemon the record identifies.</summary>
    public DaemonAlreadyRunningException(string socketPath, int? pid = null)
        : base(pid is { } value
            ? $"A daemon (pid {value}) already owns '{socketPath}'; refusing to start a second one."
            : $"A daemon is already listening on '{socketPath}'; refusing to start a second one.")
    {
        SocketPath = socketPath;
    }

    /// <summary>The socket a live daemon already owns.</summary>
    public string SocketPath { get; }
}

/// <summary>Listens on a Unix domain socket, or on a token-authenticated loopback endpoint on
/// Windows, and answers one request per connection from an <see cref="OperationSessionHost"/> and a
/// <see cref="CommandSessionHost"/>. A submit or attach streams progress frames until the operation
/// ends; a command selection streams its own sequence-numbered events. The connection closing does
/// not stop the operation, which is the whole point — a client can detach and re-attach a live view
/// later.</summary>
public sealed class DaemonServer
{
    private static readonly TimeSpan ReloadIdleGrace = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private const int MaximumRequestChars = 4 * 1024 * 1024;

    private readonly OperationSessionHost _host;
    private readonly DaemonSubmitResolver _resolve;
    private readonly OperationEventHub _events;
    private readonly CommandSessionHost? _commands;
    private readonly CancellationTokenSource _stopping = new();
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Creates a server that hosts submitted work in <paramref name="host"/> and turns
    /// submit requests into work through <paramref name="resolve"/>. Without a command host the
    /// daemon still hosts kernel operations but refuses <see cref="DaemonProtocol.Command"/>.</summary>
    public DaemonServer(
        OperationSessionHost host,
        DaemonSubmitResolver resolve,
        OperationEventHub? events = null,
        CommandSessionHost? commands = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(resolve);
        _host = host;
        _resolve = resolve;
        _events = events ?? new OperationEventHub();
        _commands = commands;
    }

    /// <summary>True once a <see cref="DaemonProtocol.Reload"/> request was acknowledged. The
    /// composition root reads it after <see cref="RunAsync"/> returns and swaps to the next
    /// generation in the same process; an ordinary stop leaves it false.</summary>
    public bool ReloadRequested { get; private set; }

    /// <summary>Verifies that no other launcher owns the endpoint, throwing
    /// <see cref="DaemonAlreadyRunningException"/> without changing the socket or the pid file. A
    /// caller that does preparatory work before binding (journal recovery, for instance) calls this
    /// first so a second daemon refuses before it touches shared state.</summary>
    public static async Task EnsureStartableAsync(
        string socketPath, string? pidPath, CancellationToken ct)
    {
        if (await DaemonClient.IsListeningAsync(socketPath, ct).ConfigureAwait(false))
            throw new DaemonAlreadyRunningException(socketPath);
        if (pidPath is not null
            && DaemonPidFile.Read(pidPath) is { } recorded
            && recorded.Pid != Environment.ProcessId
            && DaemonPidFile.Matches(recorded))
        {
            throw new DaemonAlreadyRunningException(socketPath, recorded.Pid);
        }
    }

    /// <summary>Binds the endpoint without deleting another live daemon's socket. A failed bind is
    /// probed: a live listener means another launcher won the race, while a refused connection
    /// means the file is stale and may be replaced once. This closes the probe-to-unlink window a
    /// second start could otherwise use to orphan the first daemon's socket.</summary>
    private static async Task<Socket> BindEndpointAsync(
        string socketPath, CancellationToken ct)
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(socketPath));
            return listener;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            listener.Dispose();
            if (await DaemonClient.IsListeningAsync(socketPath, ct).ConfigureAwait(false))
                throw new DaemonAlreadyRunningException(socketPath);
        }
        catch
        {
            listener.Dispose();
            throw;
        }

        // The endpoint refused a connection, so it is stale. Replace it once; a concurrent daemon
        // that binds first makes this second attempt fail with the same refusal.
        File.Delete(socketPath);
        listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(socketPath));
            return listener;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            listener.Dispose();
            throw new DaemonAlreadyRunningException(socketPath);
        }
        catch
        {
            listener.Dispose();
            throw;
        }
    }

    /// <summary>Binds the socket and serves until the token trips or a stop request arrives. A live
    /// listener or a pid file that still identifies a live launcher process is refused with
    /// <see cref="DaemonAlreadyRunningException"/> before the socket is touched; only a stale socket
    /// is replaced. When <paramref name="pidPath"/> is given, the daemon records its own identity
    /// there once bound and removes it on shutdown.</summary>
    public async Task RunAsync(string socketPath, CancellationToken ct, string? pidPath = null)
    {
        if (OperatingSystem.IsWindows())
        {
            await RunWindowsAsync(socketPath, ct, pidPath).ConfigureAwait(false);
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopping.Token);
        // A reload stops accepting but must not cancel the command that requested it. A stop does:
        // this token is the lifetime of in-flight connection handlers, separate from the accept loop.
        using var handlers = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);

        await EnsureStartableAsync(socketPath, pidPath, ct).ConfigureAwait(false);

        using var listener = await BindEndpointAsync(socketPath, ct).ConfigureAwait(false);
        listener.Listen(backlog: 16);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        if (pidPath is not null)
            DaemonPidFile.WriteCurrent(pidPath);
        try
        {
            while (!linked.IsCancellationRequested)
            {
                Socket connection;
                try
                {
                    connection = await listener.AcceptAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                _ = HandleAsync(connection, handlers.Token);
            }
        }
        finally
        {
            // Close the endpoint first so no new request enters this generation. Keep the pid file
            // until the drain finishes: it is what stops a second `daemon start` from treating the
            // handoff window as an absent daemon.
            if (File.Exists(socketPath))
                File.Delete(socketPath);
            if (_commands is not null)
            {
                // A reload hands the ledger over: let hosted command sessions finish so their
                // terminal frames are published before the next generation takes the socket. A
                // stop keeps the historical behaviour and interrupts them immediately.
                var drained = ReloadRequested
                    && await _commands.WaitForIdleAsync(ReloadIdleGrace).ConfigureAwait(false);
                if (!drained)
                    await _commands.ShutdownAsync().ConfigureAwait(false);
            }
            if (ReloadRequested)
            {
                // A command child can submit an operation before it exits, so drain commands first.
                // Module handlers may still be running that work; a timeout leaves it running and
                // the runtime defers collection until it returns.
                await _host.WaitForIdleAsync(ReloadIdleGrace).ConfigureAwait(false);
            }
            if (pidPath is not null)
                DaemonPidFile.DeleteIfOwned(pidPath, Environment.ProcessId);
        }
    }

    private async Task HandleAsync(Socket connection, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            await using var stream = new NetworkStream(connection, ownsSocket: true);
            await HandleStreamAsync(stream, token: null, ct).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    private async Task HandleStreamAsync(
        Stream stream, string? token, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            var bounded = new DaemonProtocol.BoundedLineReader(reader, MaximumRequestChars);
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshake.CancelAfter(HandshakeTimeout);
            if (token is not null)
            {
                var supplied = await bounded.ReadLineAsync(handshake.Token).ConfigureAwait(false);
                if (!TokenMatches(token, supplied))
                    return;
            }
            var request = await DaemonProtocol.ReadAsync<DaemonRequest>(bounded, handshake.Token)
                .ConfigureAwait(false);
            if (request is null)
                return;
            await DispatchAsync(stream, request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // A shutting-down daemon or a detaching client ends the connection; the operation lives on.
        }
        catch (IOException)
        {
            // The client hung up mid-stream (a detach). Nothing to do; the operation keeps running.
        }
    }

    private static bool TokenMatches(string expected, string? supplied)
    {
        if (supplied is null)
            return false;
        var left = Encoding.UTF8.GetBytes(expected);
        var right = Encoding.UTF8.GetBytes(supplied);
        return left.Length == right.Length
            && CryptographicOperations.FixedTimeEquals(left, right);
    }

    /// <summary>The Windows listener: loopback TCP plus a per-run bearer token, published as a
    /// private endpoint record. A held lock file closes the start race that two loopback listeners
    /// would otherwise both win; the Unix socket's bind is its own race-free lock.</summary>
    private async Task RunWindowsAsync(
        string endpointPath, CancellationToken ct, string? pidPath)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopping.Token);
        using var handlers = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        var lockDirectory = Path.GetDirectoryName(Path.GetFullPath(endpointPath));
        if (!string.IsNullOrWhiteSpace(lockDirectory))
            Directory.CreateDirectory(lockDirectory);
        FileStream lease;
        try
        {
            // A file handle is not thread-affine, unlike Mutex: the server awaits between acquire
            // and dispose. FileShare.None is the cross-process lock on Windows.
            lease = new FileStream(
                endpointPath + ".lock",
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (IOException)
        {
            throw new DaemonAlreadyRunningException(endpointPath);
        }

        try
        {
            await EnsureStartableAsync(endpointPath, pidPath, ct).ConfigureAwait(false);
            DaemonEndpoint.Delete(endpointPath);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(backlog: 16);
            var endpoint = new DaemonEndpointRecord(
                ((IPEndPoint)listener.LocalEndpoint).Port,
                DaemonEndpoint.NewToken());
            try
            {
                DaemonEndpoint.Write(endpointPath, endpoint);
                if (pidPath is not null)
                    DaemonPidFile.WriteCurrent(pidPath);
                while (!linked.IsCancellationRequested)
                {
                    TcpClient connection;
                    try
                    {
                        connection = await listener.AcceptTcpClientAsync(linked.Token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    connection.NoDelay = true;
                    _ = Task.Run(async () =>
                    {
                        using var client = connection;
                        await using var stream = client.GetStream();
                        await HandleStreamAsync(stream, endpoint.Token, handlers.Token)
                            .ConfigureAwait(false);
                    }, CancellationToken.None);
                }
            }
            finally
            {
                listener.Stop();
                DaemonEndpoint.DeleteIfOwned(endpointPath, endpoint);
                if (_commands is not null)
                {
                    var drained = ReloadRequested
                        && await _commands.WaitForIdleAsync(ReloadIdleGrace).ConfigureAwait(false);
                    if (!drained)
                        await _commands.ShutdownAsync().ConfigureAwait(false);
                }
                if (ReloadRequested)
                    await _host.WaitForIdleAsync(ReloadIdleGrace).ConfigureAwait(false);
                if (pidPath is not null)
                    DaemonPidFile.DeleteIfOwned(pidPath, Environment.ProcessId);
            }
        }
        finally
        {
            lease.Dispose();
        }
    }

    private async Task DispatchAsync(Stream stream, DaemonRequest request, CancellationToken ct)
    {
        if (request.ProtocolVersion is { } protocol
            && protocol != DaemonProtocol.CurrentVersion)
        {
            await WriteErrorAsync(
                    stream,
                    DaemonErrorCode.ProtocolMismatch,
                    $"The request speaks daemon protocol {protocol}; this daemon speaks "
                    + $"{DaemonProtocol.CurrentVersion}. Restart the daemon.",
                    ct)
                .ConfigureAwait(false);
            return;
        }

        switch (request.Op)
        {
            case DaemonProtocol.List:
                await DaemonProtocol.WriteAsync(
                    stream, new DaemonFrame(DaemonFrame.OpsKind, Ops: List()), ct)
                    .ConfigureAwait(false);
                break;

            case DaemonProtocol.Submit:
                var resolution = await _resolve(request, ct).ConfigureAwait(false);
                if (resolution.Spec is not { } spec)
                {
                    await DaemonProtocol.WriteAsync(
                        stream,
                        new DaemonFrame(
                            DaemonFrame.Error, Message: resolution.Error ?? "unresolved submit"),
                        ct).ConfigureAwait(false);
                    return;
                }
                var ticket = _host.Submit(spec.OperationId, spec.Title, spec.Run);
                await DaemonProtocol.WriteAsync(
                    stream, new DaemonFrame(DaemonFrame.Ack, OperationId: ticket.OperationId),
                    ct).ConfigureAwait(false);
                await StreamAsync(stream, ticket.OperationId, ct).ConfigureAwait(false);
                break;

            case DaemonProtocol.Attach:
                if (string.IsNullOrWhiteSpace(request.Id))
                    await WriteErrorAsync(
                        stream, DaemonErrorCode.InvalidArgument,
                        "attach needs an operation id", ct).ConfigureAwait(false);
                else if (_commands?.Contains(request.Id) == true)
                    await StreamCommandAsync(stream, request.Id, ct).ConfigureAwait(false);
                else
                    await StreamAsync(stream, request.Id, ct).ConfigureAwait(false);
                break;

            case DaemonProtocol.Command:
                await DispatchCommandAsync(stream, request, ct).ConfigureAwait(false);
                break;

            case DaemonProtocol.Watch:
                await DispatchWatchAsync(stream, request, ct).ConfigureAwait(false);
                break;

            case DaemonProtocol.Answer:
                await DispatchAnswerAsync(stream, request, ct).ConfigureAwait(false);
                break;

            case DaemonProtocol.Cancel:
                var canceled = !string.IsNullOrWhiteSpace(request.Id)
                    && (_host.Cancel(request.Id)
                        || (_commands?.Cancel(request.Id) ?? false));
                await DaemonProtocol.WriteAsync(
                    stream,
                    canceled
                        ? new DaemonFrame(DaemonFrame.Ack, OperationId: request.Id)
                        : new DaemonFrame(
                            DaemonFrame.Error,
                            Message: "no such operation",
                            Code: DaemonErrorCode.NotFound),
                    ct).ConfigureAwait(false);
                break;

            case DaemonProtocol.Status:
                await DaemonProtocol.WriteAsync(
                    stream,
                    new DaemonFrame(DaemonFrame.Ack, Message: "ok")
                    {
                        DaemonVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3)
                            ?? "unknown",
                        DaemonProtocolVersion = DaemonProtocol.CurrentVersion,
                    },
                    ct).ConfigureAwait(false);
                break;

            case DaemonProtocol.Stop:
                await DaemonProtocol.WriteAsync(
                    stream, new DaemonFrame(DaemonFrame.Ack, Message: "stopping"), ct).ConfigureAwait(false);
                _stop.Cancel();
                _stopping.Cancel();
                break;

            case DaemonProtocol.Reload:
                // Ack first: cancelling the token this connection runs under would turn the write
                // into an OperationCanceledException and the requester would never see the handoff.
                await DaemonProtocol.WriteAsync(
                    stream, new DaemonFrame(DaemonFrame.Ack, Message: "reloading"), ct)
                    .ConfigureAwait(false);
                ReloadRequested = true;
                _stopping.Cancel();
                break;

            default:
                await WriteErrorAsync(
                    stream, DaemonErrorCode.InvalidArgument,
                    $"unknown op '{request.Op}'", ct).ConfigureAwait(false);
                break;
        }
    }

    private async Task DispatchCommandAsync(
        Stream stream, DaemonRequest request, CancellationToken ct)
    {
        if (_commands is null)
        {
            await WriteErrorAsync(
                stream, DaemonErrorCode.Unsupported,
                "this daemon does not host command sessions", ct).ConfigureAwait(false);
            return;
        }
        if (request.Argv is not { Count: > 0 } argv)
        {
            await WriteErrorAsync(
                stream, DaemonErrorCode.InvalidArgument,
                "a command argv is required", ct).ConfigureAwait(false);
            return;
        }
        var oneShot = request.Wait == true;
        var timeout = TimeSpan.FromSeconds(
            Math.Clamp(request.TimeoutSeconds ?? (oneShot ? 180 : 1800), 1, 24 * 60 * 60));
        if (oneShot)
        {
            try
            {
                // A reload stops accepting but does not cancel this handler token; a stop does. The
                // idle drain above waits for the child before the generation is unloaded.
                var outcome = await _commands.RunAsync(argv, timeout, ct).ConfigureAwait(false);
                var result = CommandEnvelope.Parse(
                    outcome.Stdout, outcome.Stderr, outcome.ExitCode);
                await DaemonProtocol.WriteAsync(
                    stream, new DaemonFrame(DaemonFrame.ResultKind, Command: result), ct)
                    .ConfigureAwait(false);
                await DaemonProtocol.WriteAsync(
                    stream,
                    new DaemonFrame(
                        DaemonFrame.FinishedKind,
                        Status: result.Succeeded ? "succeeded" : "failed",
                        ErrorText: result.Error,
                        ExitCode: result.Succeeded ? 0 : result.ExitCode),
                    ct).ConfigureAwait(false);
            }
            catch (CommandDeadlineException exception)
            {
                await WriteErrorAsync(
                    stream, DaemonErrorCode.DeadlineExceeded, exception.Message, ct)
                    .ConfigureAwait(false);
            }
            catch (CommandStartException exception)
            {
                await WriteErrorAsync(
                    stream, DaemonErrorCode.Unavailable, exception.Message, ct)
                    .ConfigureAwait(false);
            }
            return;
        }

        var operationId = string.IsNullOrWhiteSpace(request.OperationId)
            ? $"command-{Guid.NewGuid():N}"
            : request.OperationId;
        try
        {
            _commands.Start(operationId, argv, timeout);
        }
        catch (CommandLimitExceededException exception)
        {
            await WriteErrorAsync(
                stream, DaemonErrorCode.ResourceExhausted, exception.Message, ct)
                .ConfigureAwait(false);
            return;
        }
        catch (CommandStartException exception)
        {
            await WriteErrorAsync(
                stream, DaemonErrorCode.Unavailable, exception.Message, ct)
                .ConfigureAwait(false);
            return;
        }
        await DaemonProtocol.WriteAsync(
            stream, new DaemonFrame(DaemonFrame.Ack, OperationId: operationId), ct)
            .ConfigureAwait(false);
    }

    private async Task DispatchWatchAsync(
        Stream stream, DaemonRequest request, CancellationToken ct)
    {
        var operationId = request.Id ?? string.Empty;
        if (string.IsNullOrEmpty(operationId))
        {
            await DaemonProtocol.WriteAsync(
                stream, new DaemonFrame(DaemonFrame.Ack), ct).ConfigureAwait(false);
            var after = request.AfterSequence ?? 0;
            await foreach (var frame in _events.SubscribeAll(ct).ConfigureAwait(false))
                // The unfiltered tail is live-only; a caller's checkpoint still suppresses events
                // it already saw, matching the stream the edge has always offered.
                if (frame.Sequence > after)
                    await DaemonProtocol.WriteAsync(stream, frame, ct).ConfigureAwait(false);
            return;
        }
        if (!(_commands?.Contains(operationId) ?? false) && !_host.Contains(operationId))
        {
            await WriteErrorAsync(
                stream, DaemonErrorCode.NotFound,
                $"unknown operation '{operationId}'", ct).ConfigureAwait(false);
            return;
        }
        await DaemonProtocol.WriteAsync(
            stream, new DaemonFrame(DaemonFrame.Ack, OperationId: operationId), ct)
            .ConfigureAwait(false);
        await foreach (var frame in _events
            .Subscribe(operationId, request.AfterSequence ?? 0, ct)
            .ConfigureAwait(false))
            await DaemonProtocol.WriteAsync(stream, frame, ct).ConfigureAwait(false);
    }

    private async Task DispatchAnswerAsync(
        Stream stream, DaemonRequest request, CancellationToken ct)
    {
        var operationId = request.Id ?? string.Empty;
        if (string.IsNullOrWhiteSpace(operationId)
            || _commands?.Contains(operationId) != true)
        {
            await WriteErrorAsync(
                stream, DaemonErrorCode.NotFound,
                $"unknown operation '{operationId}'", ct).ConfigureAwait(false);
            return;
        }
        var accepted = await _commands.AnswerAsync(
            operationId,
            new CommandSessionHost.PromptAnswer(
                request.PromptId ?? string.Empty,
                request.Confirmed ?? false,
                request.Text ?? string.Empty,
                request.HasSelection ?? false,
                request.SelectedIndex ?? 0),
            ct).ConfigureAwait(false);
        await DaemonProtocol.WriteAsync(
            stream,
            new DaemonFrame(DaemonFrame.Ack, OperationId: operationId, Accepted: accepted),
            ct).ConfigureAwait(false);
    }

    private async Task StreamAsync(Stream stream, string operationId, CancellationToken ct)
    {
        await foreach (var snapshot in _host.Attach(operationId, ct).ConfigureAwait(false))
            await DaemonProtocol.WriteAsync(
                stream, new DaemonFrame(DaemonFrame.ProgressKind, Progress: snapshot), ct)
                .ConfigureAwait(false);
    }

    /// <summary>Adapts a command session to the surface-neutral progress shape <c>attach</c> has
    /// always streamed: one current snapshot, then a snapshot per live progress frame, then the
    /// terminal one. Log and prompt frames stay available through <c>watch</c>.</summary>
    private async Task StreamCommandAsync(
        Stream stream, string operationId, CancellationToken ct)
    {
        if (_commands?.Snapshot(operationId) is not { } current)
            return;
        await DaemonProtocol.WriteAsync(
            stream,
            new DaemonFrame(DaemonFrame.ProgressKind, Progress: ToProgress(current)),
            ct).ConfigureAwait(false);
        if (_commands.IsFinished(operationId))
            return;
        var after = _events.LastSequence(operationId);
        await foreach (var frame in _events.Subscribe(operationId, after, ct)
            .ConfigureAwait(false))
        {
            if (frame.Type == DaemonFrame.ProgressKind
                && frame.CommandProgress is { } progress)
            {
                await DaemonProtocol.WriteAsync(
                    stream,
                    new DaemonFrame(
                        DaemonFrame.ProgressKind,
                        Progress: new OperationProgress(
                            operationId,
                            OperationStatus.Running,
                            progress.StageKey,
                            progress.Stage,
                            progress.Fraction,
                            progress.CompletedFiles,
                            progress.TotalFiles,
                            progress.CompletedBytes,
                            progress.TotalBytes,
                            progress.CurrentItem)),
                    ct).ConfigureAwait(false);
            }
            else if (frame.Type == DaemonFrame.FinishedKind
                && _commands.Snapshot(operationId) is { } terminal)
            {
                await DaemonProtocol.WriteAsync(
                    stream,
                    new DaemonFrame(DaemonFrame.ProgressKind, Progress: ToProgress(terminal)),
                    ct).ConfigureAwait(false);
                return;
            }
        }
        // The finish can race the subscription: the terminal frame may already be behind the
        // resume point. Emit the current snapshot so the view still ends on the real status.
        if (_commands.Snapshot(operationId) is { } settled)
            await DaemonProtocol.WriteAsync(
                stream,
                new DaemonFrame(DaemonFrame.ProgressKind, Progress: ToProgress(settled)),
                ct).ConfigureAwait(false);
    }

    private IReadOnlyList<DaemonOpSummary> List()
    {
        var operations = _host.List()
            .Select(snapshot => new DaemonOpSummary(
                snapshot.OperationId,
                snapshot.Title,
                OperationEventHub.StatusText(snapshot.Status),
                snapshot.Fraction,
                snapshot.Stage,
                snapshot.StartedAt,
                snapshot.CompletedAt,
                _events.LastSequence(snapshot.OperationId),
                snapshot.StartedAt.ToUnixTimeMilliseconds(),
                snapshot.CompletedAt?.ToUnixTimeMilliseconds() ?? 0))
            .ToList();
        if (_commands is not null)
            operations.AddRange(_commands.List().Select(snapshot => new DaemonOpSummary(
                snapshot.OperationId,
                snapshot.Label,
                OperationEventHub.StatusText(snapshot.Status),
                snapshot.Fraction,
                snapshot.Stage,
                snapshot.StartedAt,
                snapshot.CompletedAt,
                _events.LastSequence(snapshot.OperationId),
                snapshot.StartedAt.ToUnixTimeMilliseconds(),
                snapshot.CompletedAt?.ToUnixTimeMilliseconds() ?? 0)));
        // Newest started first, the order every surface already expects.
        operations.Sort((left, right) => right.StartedAt.CompareTo(left.StartedAt));
        return operations;
    }

    private static OperationProgress ToProgress(CommandSessionSnapshot snapshot) =>
        new(
            snapshot.OperationId,
            snapshot.Status,
            snapshot.Stage,
            snapshot.Stage,
            snapshot.Fraction,
            0,
            0,
            0,
            0);

    private static Task WriteErrorAsync(
        Stream stream, string code, string message, CancellationToken ct) =>
        DaemonProtocol.WriteAsync(
            stream,
            new DaemonFrame(DaemonFrame.Error, Message: message, Code: code),
            ct);
}
