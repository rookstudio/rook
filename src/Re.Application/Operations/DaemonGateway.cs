using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace Re.Application.Operations;

/// <summary>Sends one request to a daemon and yields its reply frames. Defaults to a real Unix
/// domain socket via <see cref="DaemonClient"/>; a fake lets lifecycle logic be tested without a
/// socket.</summary>
public delegate IAsyncEnumerable<DaemonFrame> DaemonSender(
    string socketPath, DaemonRequest request, CancellationToken ct);

/// <summary>The outcome of a lifecycle command, so a surface can report exactly what changed.</summary>
public enum DaemonLifecycle
{
    /// <summary>A start found the daemon already listening; nothing was spawned.</summary>
    AlreadyRunning,
    /// <summary>A start spawned the daemon and saw it begin listening.</summary>
    Started,
    /// <summary>A start spawned the daemon but it never began listening in time.</summary>
    StartTimedOut,
    /// <summary>A stop found no running daemon.</summary>
    NotRunning,
    /// <summary>A stop asked the daemon to shut down and saw it stop listening.</summary>
    Stopped,
    /// <summary>A stop fell back to signalling the recorded pid because the socket did not answer.</summary>
    Signalled,
    /// <summary>A stop refused to signal because the pid file does not identify the process this
    /// launcher started; the pid may have been reused, so nothing was killed.</summary>
    StalePid,
}

/// <summary>A point-in-time view of the daemon for a status surface. <paramref name="PidAlive"/> is
/// true only when the recorded pid still matches its start time, so a reused pid reads as stale.
/// The identity properties are null when an older daemon answers without the handshake.</summary>
public sealed record DaemonStatus(bool Listening, int? Pid, bool PidAlive, string SocketPath)
{
    /// <summary>The daemon process's launcher version, or null when the daemon predates the
    /// identity handshake.</summary>
    public string? DaemonVersion { get; init; }

    /// <summary>The daemon's wire-contract version, or null for an older daemon.</summary>
    public int? ProtocolVersion { get; init; }

    /// <summary>True when the daemon speaks this CLI's wire contract; null when it did not say.</summary>
    public bool? ProtocolCompatible { get; init; }
}

/// <summary>The daemon still runs an image from another generation; the caller must restart it.</summary>
internal sealed class DaemonProtocolMismatchException(string message) : Exception(message);

/// <summary>Client-side lifecycle over a daemon: start, stop, status, and the request round trips
/// the CLI drives. The transport and process spawn are seams, so this is unit-testable against an
/// in-process server and a fake launcher rather than a spawned binary.</summary>
public sealed class DaemonGateway
{
    private readonly string _socketPath;
    private readonly string _pidPath;
    private readonly IDaemonLauncher _launcher;
    private readonly DaemonSender _sender;
    private readonly TimeSpan _startTimeout;

    /// <summary>Creates a gateway over one socket and pid file, spawning through
    /// <paramref name="launcher"/> and talking over <paramref name="sender"/> (a real socket by
    /// default).</summary>
    public DaemonGateway(
        string socketPath,
        string pidPath,
        IDaemonLauncher launcher,
        DaemonSender? sender = null,
        TimeSpan? startTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pidPath);
        ArgumentNullException.ThrowIfNull(launcher);
        _socketPath = socketPath;
        _pidPath = pidPath;
        _launcher = launcher;
        _sender = sender ?? DaemonClient.SendAsync;
        _startTimeout = startTimeout ?? TimeSpan.FromSeconds(10);
    }

    /// <summary>The socket the daemon listens on.</summary>
    public string SocketPath => _socketPath;

    /// <summary>Whether a daemon is currently accepting connections.</summary>
    public Task<bool> IsRunningAsync(CancellationToken ct) =>
        DaemonClient.IsListeningAsync(_socketPath, ct);

    /// <summary>Sends one request and yields its reply frames in order. A command-shaped request
    /// first proves that the daemon speaks this build's wire contract; an old daemon is refused
    /// with an actionable restart instead of executing a shape it may misread.</summary>
    public async IAsyncEnumerable<DaemonFrame> SendAsync(
        DaemonRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (RequiresCompatibleDaemon(request.Op))
            await EnsureCompatibleAsync(ct).ConfigureAwait(false);
        await foreach (var frame in _sender(
                           _socketPath,
                           request with { ProtocolVersion = DaemonProtocol.CurrentVersion },
                           ct)
                       .WithCancellation(ct)
                       .ConfigureAwait(false))
        {
            yield return frame;
        }
    }

    private Task<DaemonStatus>? _statusProbe;
    private bool _protocolChecked;

    private async Task EnsureCompatibleAsync(CancellationToken ct)
    {
        if (_protocolChecked)
            return;
        _statusProbe ??= StatusAsync(ct);
        var status = await _statusProbe.ConfigureAwait(false);
        if (!status.Listening || status.ProtocolCompatible == true)
        {
            _protocolChecked = true;
            return;
        }
        throw new DaemonProtocolMismatchException(
            status.ProtocolVersion is { } protocol
                ? $"The daemon speaks protocol {protocol}; this launcher speaks "
                  + $"{DaemonProtocol.CurrentVersion}. Run `rl daemon stop` and start it again."
                : "The daemon predates the identity handshake. Run `rl daemon stop` and start it "
                  + "again.");
    }

    private static bool RequiresCompatibleDaemon(string operation) => operation is
        DaemonProtocol.Command or DaemonProtocol.Submit or DaemonProtocol.Attach
        or DaemonProtocol.Answer or DaemonProtocol.Watch;

    /// <summary>Counts operations the daemon still reports as active. Null means the daemon could
    /// not be asked, so a caller must not assume it is safe to stop.</summary>
    public async Task<int?> ActiveOperationsAsync(CancellationToken ct)
    {
        if (!await IsRunningAsync(ct).ConfigureAwait(false))
            return 0;
        var active = 0;
        try
        {
            await foreach (var frame in SendAsync(
                    new DaemonRequest(DaemonProtocol.List), ct)
                .ConfigureAwait(false))
            {
                if (frame.Type == DaemonFrame.Error)
                    return null;
                foreach (var operation in frame.Ops ?? [])
                {
                    if (operation.CompletedAt is null)
                        active++;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException)
        {
            return null;
        }

        return active;
    }

    /// <summary>Stops a daemon and starts the executable that now owns the same path. Used after a
    /// launcher update, when the running process still carries the replaced image.</summary>
    public async Task<DaemonLifecycle> RestartAsync(CancellationToken ct)
    {
        await StopAsync(ct).ConfigureAwait(false);
        return await StartAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Asks the daemon to cancel one hosted operation. Cancellation is owned by the
    /// operation's token, not by this connection; detaching the caller never cancels the work.</summary>
    public async Task<bool> CancelAsync(string operationId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        await foreach (var frame in SendAsync(
                new DaemonRequest(DaemonProtocol.Cancel, Id: operationId), ct)
            .ConfigureAwait(false))
        {
            if (frame.Type == DaemonFrame.Error)
                return false;
            if (frame.Type == DaemonFrame.Ack)
                return true;
        }
        return false;
    }

    /// <summary>Asks a running daemon to hand over to a fresh generation. The current connection is
    /// abandoned as soon as the acknowledgement arrives: the caller may itself be a command session
    /// hosted by that daemon, so waiting for the socket to close would deadlock the handoff. False
    /// means no daemon was listening or the daemon refused the request.</summary>
    public async Task<bool> RequestReloadAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var frame in SendAsync(
                    new DaemonRequest(DaemonProtocol.Reload), ct)
                .ConfigureAwait(false))
            {
                if (frame.Type == DaemonFrame.Error)
                    return false;
                if (frame.Type == DaemonFrame.Ack)
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            // No daemon behind the socket (gone, refused, or not yet listening).
            return false;
        }
        return false;
    }

    /// <summary>Attaches and returns the very first frame — the earliest replayed snapshot, an error,
    /// or a terminal status — then detaches. This is the machine-readable attach: one bounded,
    /// point-in-time answer instead of a live stream that would block until the operation ends.
    /// Null means the daemon ended the reply without a frame, i.e. it hosts no such operation.</summary>
    public async Task<DaemonFrame?> AttachFirstAsync(string operationId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        await foreach (var frame in SendAsync(
                new DaemonRequest(DaemonProtocol.Attach, Id: operationId), ct)
            .ConfigureAwait(false))
        {
            return frame;
        }
        return null;
    }

    /// <summary>Starts the daemon unless one is already listening, then waits for it to accept.</summary>
    public async Task<DaemonLifecycle> StartAsync(CancellationToken ct)
    {
        if (await IsRunningAsync(ct).ConfigureAwait(false))
            return DaemonLifecycle.AlreadyRunning;
        await _launcher.StartAsync(ct).ConfigureAwait(false);
        var deadline = DateTimeOffset.UtcNow + _startTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await IsRunningAsync(ct).ConfigureAwait(false))
                return DaemonLifecycle.Started;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        return DaemonLifecycle.StartTimedOut;
    }

    /// <summary>Asks a running daemon to shut down gracefully. Only when the socket stops answering
    /// does it fall back to signalling the recorded pid — and only after proving the record still
    /// names this launcher's process, so a reused pid is refused rather than killed.</summary>
    public async Task<DaemonLifecycle> StopAsync(CancellationToken ct)
    {
        if (!await IsRunningAsync(ct).ConfigureAwait(false))
        {
            return ReadRecord() is { } recorded
                ? await StopRecordedAsync(recorded, ct).ConfigureAwait(false)
                : DaemonLifecycle.NotRunning;
        }

        try
        {
            await foreach (var _ in SendAsync(new DaemonRequest(DaemonProtocol.Stop), ct)
                .ConfigureAwait(false))
            {
                // Drain the ack; the daemon stops its accept loop once it has replied.
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            // The daemon may close the connection as it tears down; that is the stop we asked for.
        }
        var deadline = DateTimeOffset.UtcNow + _startTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (!await IsRunningAsync(ct).ConfigureAwait(false))
                return DaemonLifecycle.Stopped;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        // The socket still answers after the grace period: escalate through the verified pid. With
        // no record to verify, nothing is signalled and the old "stopped" answer is kept.
        return ReadRecord() is { } record
            ? await StopRecordedAsync(record, ct).ConfigureAwait(false)
            : DaemonLifecycle.Stopped;
    }

    /// <summary>Reads the daemon's liveness and recorded pid without changing anything. A recorded
    /// pid that no longer matches its start time reads as not alive, so a reused pid is never shown
    /// as this daemon.</summary>
    public async Task<DaemonStatus> StatusAsync(CancellationToken ct)
    {
        var listening = await IsRunningAsync(ct).ConfigureAwait(false);
        var record = ReadRecord();
        DaemonFrame? identity = null;
        if (listening)
        {
            try
            {
                await foreach (var frame in SendAsync(
                        new DaemonRequest(DaemonProtocol.Status), ct)
                    .ConfigureAwait(false))
                {
                    if (frame.Type == DaemonFrame.Ack)
                    {
                        identity = frame;
                        break;
                    }
                    if (frame.Type == DaemonFrame.Error)
                        break;
                }
            }
            catch (Exception exception) when (exception is IOException or SocketException)
            {
                // The liveness probe already said the socket answers; a status round trip that
                // raced a shutdown still reports the lifecycle it observed.
            }
        }

        return new DaemonStatus(
            listening,
            record?.Pid,
            record is { } value && DaemonPidFile.IsLive(value),
            _socketPath)
        {
            DaemonVersion = identity?.DaemonVersion,
            ProtocolVersion = identity?.DaemonProtocolVersion,
            ProtocolCompatible = identity?.DaemonProtocolVersion is { } protocol
                ? protocol == DaemonProtocol.CurrentVersion
                : null,
        };
    }

    private DaemonPidRecord? ReadRecord()
    {
        try
        {
            return DaemonPidFile.Read(_pidPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A verified record is a daemon whose socket vanished or is still starting: ask it to stop
    // through SIGTERM, wait a bounded time, then escalate. A record that no longer matches means the
    // pid was reused and must be reported stale rather than signalled.
    private async Task<DaemonLifecycle> StopRecordedAsync(DaemonPidRecord record, CancellationToken ct)
    {
        if (!DaemonPidFile.Matches(record))
            return DaemonLifecycle.StalePid;
        if (!DaemonPidFile.RequestStop(record))
            return DaemonLifecycle.StalePid;

        var deadline = DateTimeOffset.UtcNow + _startTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (!DaemonPidFile.Matches(record))
                return DaemonLifecycle.Signalled;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        // Identity is re-verified inside KillVerified, so a pid reused during the wait is refused.
        DaemonPidFile.KillVerified(record);
        return DaemonLifecycle.Signalled;
    }
}
