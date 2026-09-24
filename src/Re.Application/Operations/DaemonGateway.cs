using System.Diagnostics;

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
}

/// <summary>A point-in-time view of the daemon for a status surface.</summary>
public sealed record DaemonStatus(bool Listening, int? Pid, bool PidAlive, string SocketPath);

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

    /// <summary>Sends one request and yields its reply frames in order.</summary>
    public IAsyncEnumerable<DaemonFrame> SendAsync(DaemonRequest request, CancellationToken ct) =>
        _sender(_socketPath, request, ct);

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

    /// <summary>Asks a running daemon to shut down, falling back to signalling the recorded pid when
    /// the socket does not answer.</summary>
    public async Task<DaemonLifecycle> StopAsync(CancellationToken ct)
    {
        if (!await IsRunningAsync(ct).ConfigureAwait(false))
        {
            SignalRecordedPid();
            return DaemonLifecycle.NotRunning;
        }
        try
        {
            await foreach (var _ in SendAsync(new DaemonRequest(DaemonProtocol.Stop), ct)
                .ConfigureAwait(false))
            {
                // Drain the ack; the daemon stops its accept loop once it has replied.
            }
        }
        catch (IOException)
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
        return SignalRecordedPid() ? DaemonLifecycle.Signalled : DaemonLifecycle.Stopped;
    }

    /// <summary>Reads the daemon's liveness and recorded pid without changing anything.</summary>
    public async Task<DaemonStatus> StatusAsync(CancellationToken ct)
    {
        var listening = await IsRunningAsync(ct).ConfigureAwait(false);
        var pid = ReadPid();
        return new DaemonStatus(listening, pid, pid is { } value && IsAlive(value), _socketPath);
    }

    private bool SignalRecordedPid()
    {
        if (ReadPid() is not { } pid || !IsAlive(pid))
            return false;
        try
        {
            Process.GetProcessById(pid).Kill();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private int? ReadPid()
    {
        try
        {
            return File.Exists(_pidPath) && int.TryParse(File.ReadAllText(_pidPath).Trim(), out var pid)
                ? pid
                : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            return !Process.GetProcessById(pid).HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
