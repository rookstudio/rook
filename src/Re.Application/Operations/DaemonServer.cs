using System.Net.Sockets;
using System.Text;

namespace Re.Application.Operations;

/// <summary>What a submit request resolves to: the work to host, or a reason it could not be
/// accepted. Kept surface-neutral so the server never learns what an operation actually does.</summary>
public sealed record SubmitSpec(
    string OperationId,
    string Title,
    Func<IProgress<OperationProgress>, CancellationToken, Task<OperationTerminal>> Run);

/// <summary>The outcome of resolving a submit: the work to host, or a human reason it was refused.
/// Exactly one side is set.</summary>
public sealed record SubmitResolution(SubmitSpec? Spec, string? Error)
{
    /// <summary>Accepts the request, naming the work to host.</summary>
    public static SubmitResolution Accept(SubmitSpec spec) => new(spec, null);

    /// <summary>Refuses the request with a human-readable reason.</summary>
    public static SubmitResolution Refuse(string error) => new(null, error);
}

/// <summary>Resolves a submit request into hostable work, asynchronously so a target name can be
/// resolved to an id before the operation is acked. The composition root supplies it, so the
/// transport stays free of any product knowledge.</summary>
public delegate Task<SubmitResolution> DaemonSubmitResolver(
    DaemonRequest request, CancellationToken ct);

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

/// <summary>Listens on a Unix domain socket and answers one request per connection from an
/// <see cref="OperationSessionHost"/>. A submit or attach streams progress frames until the
/// operation ends; the connection closing does not stop the operation, which is the whole point —
/// a client can detach and re-attach a live view later.</summary>
public sealed class DaemonServer
{
    private readonly OperationSessionHost _host;
    private readonly DaemonSubmitResolver _resolve;
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>Creates a server that hosts submitted work in <paramref name="host"/> and turns
    /// submit requests into work through <paramref name="resolve"/>.</summary>
    public DaemonServer(OperationSessionHost host, DaemonSubmitResolver resolve)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(resolve);
        _host = host;
        _resolve = resolve;
    }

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

    /// <summary>Binds the socket and serves until the token trips or a stop request arrives. A live
    /// listener or a pid file that still identifies a live launcher process is refused with
    /// <see cref="DaemonAlreadyRunningException"/> before the socket is touched; only a stale socket
    /// is replaced. When <paramref name="pidPath"/> is given, the daemon records its own identity
    /// there once bound and removes it on shutdown.</summary>
    public async Task RunAsync(string socketPath, CancellationToken ct, string? pidPath = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopping.Token);

        await EnsureStartableAsync(socketPath, pidPath, ct).ConfigureAwait(false);

        // Nothing is listening, so a leftover socket file is stale and safe to replace.
        if (File.Exists(socketPath))
            File.Delete(socketPath);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(socketPath));
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            // Another daemon bound between our probe and ours; its socket stays untouched.
            throw new DaemonAlreadyRunningException(socketPath);
        }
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
                _ = HandleAsync(connection, linked.Token);
            }
        }
        finally
        {
            if (File.Exists(socketPath))
                File.Delete(socketPath);
            if (pidPath is not null)
                DaemonPidFile.DeleteIfOwned(pidPath, Environment.ProcessId);
        }
    }

    private async Task HandleAsync(Socket connection, CancellationToken ct)
    {
        try
        {
            await using var stream = new NetworkStream(connection, ownsSocket: true);
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            var request = await DaemonProtocol.ReadAsync<DaemonRequest>(reader, ct).ConfigureAwait(false);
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

    private async Task DispatchAsync(Stream stream, DaemonRequest request, CancellationToken ct)
    {
        switch (request.Op)
        {
            case DaemonProtocol.List:
                await DaemonProtocol.WriteAsync(
                    stream,
                    new DaemonFrame(DaemonFrame.OpsKind, Ops: _host.List().Select(ToSummary).ToArray()),
                    ct).ConfigureAwait(false);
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
                    await DaemonProtocol.WriteAsync(
                        stream, new DaemonFrame(DaemonFrame.Error, Message: "attach needs an operation id"),
                        ct).ConfigureAwait(false);
                else
                    await StreamAsync(stream, request.Id, ct).ConfigureAwait(false);
                break;

            case DaemonProtocol.Cancel:
                var canceled = !string.IsNullOrWhiteSpace(request.Id) && _host.Cancel(request.Id);
                await DaemonProtocol.WriteAsync(
                    stream,
                    canceled
                        ? new DaemonFrame(DaemonFrame.Ack, OperationId: request.Id)
                        : new DaemonFrame(DaemonFrame.Error, Message: "no such operation"),
                    ct).ConfigureAwait(false);
                break;

            case DaemonProtocol.Status:
                await DaemonProtocol.WriteAsync(
                    stream, new DaemonFrame(DaemonFrame.Ack, Message: "ok"), ct).ConfigureAwait(false);
                break;

            case DaemonProtocol.Stop:
                await DaemonProtocol.WriteAsync(
                    stream, new DaemonFrame(DaemonFrame.Ack, Message: "stopping"), ct).ConfigureAwait(false);
                _stopping.Cancel();
                break;

            default:
                await DaemonProtocol.WriteAsync(
                    stream, new DaemonFrame(DaemonFrame.Error, Message: $"unknown op '{request.Op}'"),
                    ct).ConfigureAwait(false);
                break;
        }
    }

    private async Task StreamAsync(Stream stream, string operationId, CancellationToken ct)
    {
        await foreach (var snapshot in _host.Attach(operationId, ct).ConfigureAwait(false))
            await DaemonProtocol.WriteAsync(
                stream, new DaemonFrame(DaemonFrame.ProgressKind, Progress: snapshot), ct)
                .ConfigureAwait(false);
    }

    private static DaemonOpSummary ToSummary(OperationSessionSnapshot snapshot) =>
        new(snapshot.OperationId, snapshot.Title, snapshot.Status.ToString(), snapshot.Fraction,
            snapshot.Stage, snapshot.StartedAt, snapshot.CompletedAt);
}
