using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Re.Application.Api;
using Re.Daemon.Protocol;
using Re.LauncherHost;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon;

/// <summary>The typed daemon process host: owns the startup lease, live-endpoint probe, stale
/// cleanup, recovery under the lease, the single <see cref="LauncherRuntime"/> (one
/// core/coordinator/state hub) and its generation manager, the endpoint listener, per-run token
/// and pid identity, connection admission, daemon control and bounded shutdown. Generation
/// swapping, recovery, scheduling and placement stay host-owned; this process only routes the
/// typed protocol onto them. Pre-typed legacy daemon rows are not migrated or read.</summary>
internal sealed class DaemonProcess
{
    private readonly HostRuntime _runtime;
    private readonly DaemonProcessOptions _options;
    private readonly string _daemonVersion = LauncherIdentity.Version();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly object _sessionsGate = new();
    private readonly List<DaemonConnectionSession> _sessions = [];
    private readonly TaskCompletionSource<bool> _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _shutdownRequested =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private DaemonEndpointPathInfo? _paths;
    private DaemonLockFile? _lock;
    private DaemonEndpointListener? _listener;
    private LauncherRuntime? _launcher;
    private DaemonCallDispatcher? _dispatcher;
    private string? _token;
    private string? _tokenPath;
    private DaemonEndpointRecord? _loopbackRecord;
    private bool _boundSocket;
    private int _pid;
    private CancellationTokenSource? _daemonCts;
    private Task? _acceptTask;
    private ConsoleCancelEventHandler? _consoleCancel;
    private PosixSignalRegistration? _sigterm;
    private int _connectionCount;
    private int _pendingConnections;
    private int _shuttingDown;
    private int _draining;
    private int _shutdownRequestedFlag;
    private int _requestedGraceSeconds = 10;
    private volatile bool _requestedCancelActive;
    private int _launcherDisposed;
    private int _cleanedPublication;

    private DaemonProcess(HostRuntime runtime, DaemonProcessOptions options)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>Runs the daemon process for the supplied composed host runtime until stopped by
    /// control, signal or cancellation, returning the process exit code.</summary>
    internal static Task<int> RunAsync(
        HostRuntime runtime, CancellationToken ct = default) =>
        RunAsync(runtime, ct, DaemonProcessOptions.Default);

    internal static Task<int> RunAsync(
        HostRuntime runtime,
        CancellationToken ct,
        DaemonProcessOptions options) =>
        new DaemonProcess(runtime, options).RunAsync(ct);

    /// <summary>Creates a process instance so tests can observe readiness and stop it.</summary>
    internal static DaemonProcess Create(
        HostRuntime runtime, DaemonProcessOptions? options = null) =>
        new(runtime, options ?? DaemonProcessOptions.Default);

    /// <summary>Completes with true once the listener, token/endpoint and pid are published and
    /// the scheduler is running; false when startup refused or failed before readiness.</summary>
    internal Task<bool> Ready => _ready.Task;

    internal DaemonEndpointPathInfo EndpointPaths =>
        _paths ??= _options.EndpointPathsOverride ?? _runtime.Paths.DaemonEndpointInfo;

    internal DaemonProcessOptions Options => _options;

    internal bool IsShuttingDown => Volatile.Read(ref _shuttingDown) != 0;

    internal bool IsDraining => Volatile.Read(ref _draining) != 0;

    internal string Token =>
        _token ?? throw new InvalidOperationException("The daemon token has not been published.");

    internal LauncherRuntime Launcher =>
        _launcher ?? throw new InvalidOperationException("The daemon runtime is not initialized.");

    internal DaemonCallDispatcher Dispatcher =>
        _dispatcher ?? throw new InvalidOperationException("The daemon dispatcher is not initialized.");

    internal int ActiveConnections => Volatile.Read(ref _connectionCount);

    internal int ActiveStreams
    {
        get
        {
            var total = 0;
            foreach (var session in SnapshotSessions())
                total += session.StreamCount;
            return total;
        }
    }

    internal static DaemonCapabilities Capabilities =>
        DaemonCapabilities.Queries
        | DaemonCapabilities.Plans
        | DaemonCapabilities.Operations
        | DaemonCapabilities.Prompts
        | DaemonCapabilities.Cancel
        | DaemonCapabilities.StateWatch
        | DaemonCapabilities.OperationWatch
        | DaemonCapabilities.DaemonControl
        | DaemonCapabilities.Reload
        | DaemonCapabilities.Drain
        | DaemonCapabilities.ScheduledOperations
        | DaemonCapabilities.ModuleOperations
        | DaemonCapabilities.Diagnostics
        | DaemonCapabilities.Surfaces
        | DaemonCapabilities.SurfaceInstall
        | DaemonCapabilities.SurfaceRemove
        | DaemonCapabilities.SurfaceForm
        | DaemonCapabilities.SurfaceExchange;

    internal DaemonCapabilities AdvertisedCapabilities
    {
        get
        {
            var capabilities = Capabilities;
            if (!SupportsSurfaceInstall())
                capabilities &= ~(DaemonCapabilities.SurfaceInstall
                    | DaemonCapabilities.SurfaceRemove);
            if (!SupportsSurfaceForm())
                capabilities &= ~DaemonCapabilities.SurfaceForm;
            if (!SupportsSurfaceExchange())
                capabilities &= ~DaemonCapabilities.SurfaceExchange;
            return capabilities;
        }
    }

    private bool SupportsSurfaceInstall()
    {
        if (_launcher is null)
            return false;
        try
        {
            return _launcher.Generations.Current.SupportsSurfaceInstall;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    private bool SupportsSurfaceForm()
    {
        if (_launcher is null)
            return false;
        try
        {
            return _launcher.Generations.Current.SupportsSurfaceForm;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    private bool SupportsSurfaceExchange()
    {
        if (_launcher is null)
            return false;
        try
        {
            return _launcher.Generations.Current.SupportsSurfaceExchange;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    internal void MarkDraining() => Volatile.Write(ref _draining, 1);

    internal void ClearDraining() => Volatile.Write(ref _draining, 0);

    internal void RequestShutdown(int graceSeconds, bool cancelActive)
    {
        if (Interlocked.Exchange(ref _shutdownRequestedFlag, 1) != 0)
            return;
        _requestedGraceSeconds = Math.Clamp(graceSeconds, 0, 3600);
        _requestedCancelActive = cancelActive;
        Volatile.Write(ref _shuttingDown, 1);
        _shutdownRequested.TrySetResult();
    }

    internal async Task<int> RunAsync(CancellationToken ct)
    {
        var started = false;
        var exitCode = 0;
        var paths = EndpointPaths;
        try
        {
            try
            {
                DaemonProtocolFiles.EnsurePrivateDirectory(paths.RuntimeRoot);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Console.Error.WriteLine(
                    "daemon: cannot prepare the private runtime directory: "
                    + ApiRedaction.RedactText(exception.Message));
                return 1;
            }

            _lock = DaemonLockFile.TryAcquire(paths.LockFile, out var lockError);
            if (_lock is null)
            {
                Console.Error.WriteLine(
                    lockError ?? "daemon: another launcher holds the startup lease.");
                return 1;
            }

            // A live typed daemon, or a legacy daemon sharing the same endpoint, must be observed
            // before recovery mutates any shared durable row. A losing start touches nothing.
            var pidRecord = DaemonPidFile.Read(paths.PidFile);
            var pidAlive = pidRecord is not null && DaemonPidFile.Matches(pidRecord);
            var answering = DaemonEndpointProbe.IsAnswering(
                paths, TimeSpan.FromMilliseconds(300));
            if (pidAlive || answering)
            {
                Console.Error.WriteLine(
                    "daemon: a daemon is already running at '" + paths.Endpoint
                    + "'. Stop it before starting another; an older daemon that does not speak "
                    + "the typed protocol must be stopped and restarted.");
                return 1;
            }
            CleanupStale(paths);
            // The first status call uses both large polymorphic JSON roots. Resolve
            // them while building the generation, not on the first client's clock.
            var protocol = Task.Run(() =>
            {
                _ = DaemonProtocolJsonContext.Default.DaemonCall;
                _ = DaemonProtocolJsonContext.Default.DaemonReply;
            }, ct);

            _launcher = await LauncherRuntime.CreateAsync(
                    _runtime,
                    _options.ExternalRevision,
                    _options.TimeProvider,
                    _options.GenerationLoader,
                    Math.Max(1, _options.EventHistoryLimit),
                    Math.Max(1, _options.RetainedOperationLimit),
                    ct).ConfigureAwait(false);
            await protocol.ConfigureAwait(false);
            _launcher.Generations.ShutdownGrace = CapShutdownGrace(_options.ShutdownGrace);
            if (_options.SchedulerInitialDelay is { } schedulerInitialDelay)
                _launcher.Generations.SchedulerInitialDelay = schedulerInitialDelay;
            if (_options.SchedulerPollInterval is { } schedulerPollInterval)
                _launcher.Generations.SchedulerPollInterval = schedulerPollInterval;
            _dispatcher = new DaemonCallDispatcher(this, _launcher);

            var (listener, bindError) = DaemonEndpointListener.Bind(paths);
            if (listener is null)
            {
                Console.Error.WriteLine(
                    "daemon: " + (bindError ?? "could not bind the daemon endpoint."));
                return 1;
            }
            _listener = listener;
            _boundSocket = !paths.UsesLoopbackRecord;

            _token = DaemonEndpointStore.NewToken();
            if (paths.UsesLoopbackRecord)
            {
                var record = new DaemonEndpointRecord(
                    listener.Port!.Value, _token, DaemonWire.WireVersion);
                DaemonEndpointStore.WriteEndpoint(paths.Endpoint, record);
                _loopbackRecord = record;
            }
            else
            {
                _tokenPath = paths.TokenFile
                    ?? throw new InvalidOperationException(
                        "A Unix daemon endpoint requires a token file path.");
                DaemonEndpointStore.WriteToken(_tokenPath, _token);
            }

            var currentPid = DaemonPidFile.WriteCurrent(paths.PidFile);
            _pid = currentPid.Pid;

            _daemonCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _launcher.StartScheduling(_daemonCts.Token);
            HookSignals();
            using var cancellationRegistration = ct.Register(
                () => RequestShutdown(
                    (int)_options.SignalGrace.TotalSeconds, cancelActive: false));
            if (ct.IsCancellationRequested)
            {
                RequestShutdown((int)_options.SignalGrace.TotalSeconds, cancelActive: false);
            }
            _acceptTask = AcceptLoopAsync(listener, _daemonCts.Token);
            started = true;
            _ready.TrySetResult(true);

            await _shutdownRequested.Task.ConfigureAwait(false);
        }
        catch (ModuleRecoveryFailedException exception)
        {
            Console.Error.WriteLine(exception.Message);
            exitCode = 1;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            RequestShutdown((int)_options.SignalGrace.TotalSeconds, cancelActive: false);
            if (!started)
                exitCode = 0;
        }
        catch (OperationCanceledException)
        {
            exitCode = started ? 0 : 1;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Console.Error.WriteLine(
                "daemon: startup failed: " + ApiRedaction.RedactText(exception.Message));
            exitCode = 1;
        }
        finally
        {
            _ready.TrySetResult(started);
            await ShutdownAsync(started).ConfigureAwait(false);
        }

        return exitCode;
    }

    internal HelloResponse BuildHelloResponse(HelloRequest request, int negotiatedApiMinor)
    {
        ArgumentNullException.ThrowIfNull(request);
        var identity = ReadIdentity();
        var serverNonce = DaemonHandshake.NewNonce();
        var serverProof = DaemonHandshake.ComputeServerProof(
            _token ?? string.Empty,
            request.ClientNonce,
            serverNonce);
        return new HelloResponse(
            DaemonWire.WireVersion,
            ApplicationApiVersion.Major,
            ApplicationApiVersion.Minor,
            negotiatedApiMinor,
            _daemonVersion,
            Environment.ProcessId,
            identity.Epoch,
            identity.ModuleContractVersion,
            identity.CatalogGeneration,
            identity.CatalogDigest,
            identity.TrustMode,
            identity.StateRevision,
            AdvertisedCapabilities,
            DaemonLimits.MaxFrameBytes,
            _options.EventHistoryLimit,
            _options.RetainedOperationLimit,
            _options.MaxConcurrentCallsPerConnection,
            _options.MaxStreamsPerConnection,
            IsDraining || identity.GenerationDraining)
        {
            ServerNonce = serverNonce,
            ServerProof = serverProof,
        };
    }

    internal DaemonStatusSnapshot BuildStatusSnapshot()
    {
        var identity = ReadIdentity();
        var activeOperations = _launcher?.Core.Operations.ActiveOperationIds().Count ?? 0;
        return new DaemonStatusSnapshot(
            _daemonVersion,
            DaemonWire.WireVersion,
            ApplicationApiVersion.Major,
            ApplicationApiVersion.Minor,
            identity.Epoch,
            Environment.ProcessId,
            identity.ModuleContractVersion,
            identity.CatalogGeneration,
            identity.CatalogDigest,
            identity.TrustMode,
            identity.StateRevision,
            _startedAt,
            activeOperations,
            ActiveConnections,
            ActiveStreams,
            IsDraining || identity.GenerationDraining,
            AdvertisedCapabilities,
            DaemonLimits.MaxFrameBytes,
            _options.EventHistoryLimit,
            _options.RetainedOperationLimit,
            _options.MaxConcurrentCallsPerConnection,
            _options.MaxStreamsPerConnection);
    }

    internal void RegisterSession(DaemonConnectionSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_sessionsGate)
            _sessions.Add(session);
    }

    internal bool TryAdmitAuthenticatedConnection()
    {
        var active = Interlocked.Increment(ref _connectionCount);
        if (active <= _options.MaxConnections)
            return true;
        Interlocked.Decrement(ref _connectionCount);
        return false;
    }

    internal void OnSessionClosed(DaemonConnectionSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_sessionsGate)
            _sessions.Remove(session);
        if (session.AuthenticatedConnectionAdmitted)
        {
            var remaining = Interlocked.Decrement(ref _connectionCount);
            if (remaining < 0)
                Interlocked.Exchange(ref _connectionCount, 0);
        }
        var pending = Interlocked.Decrement(ref _pendingConnections);
        if (pending < 0)
            Interlocked.Exchange(ref _pendingConnections, 0);
    }

    private (string CatalogGeneration, string CatalogDigest, string TrustMode, string ModuleContractVersion, long StateRevision, string Epoch, bool GenerationDraining) ReadIdentity()
    {
        var launcher = _launcher
            ?? throw new InvalidOperationException("The daemon runtime is not initialized.");
        var snapshot = launcher.Core.State.Snapshot();
        var current = TryGetCurrent(launcher);
        if (current is not null)
        {
            return (
                current.CatalogGeneration,
                current.CatalogDigest,
                current.TrustMode,
                current.ModuleContractVersion,
                snapshot.Revision,
                snapshot.DaemonEpoch,
                current.IsDraining);
        }
        var (generation, digest, trustMode, contract) = launcher.Core.State.Catalog();
        return (
            generation,
            digest,
            trustMode,
            contract,
            snapshot.Revision,
            snapshot.DaemonEpoch,
            false);
    }

    private static HostGeneration? TryGetCurrent(LauncherRuntime? launcher)
    {
        if (launcher is null)
            return null;
        try
        {
            return launcher.Generations.Current;
        }
        catch (Exception exception) when (
            exception is ObjectDisposedException or InvalidOperationException)
        {
            return null;
        }
    }

    private async Task AcceptLoopAsync(DaemonEndpointListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !IsShuttingDown)
        {
            var socket = await listener.AcceptAsync(ct).ConfigureAwait(false);
            if (socket is null)
                break;
            var pendingLimit = Math.Max(64, _options.MaxConnections * 4);
            var pending = Interlocked.Increment(ref _pendingConnections);
            if (pending > pendingLimit)
            {
                Interlocked.Decrement(ref _pendingConnections);
                _ = RejectSocketAsync(
                    socket,
                    new ApiError(
                        DaemonErrorCodes.Overloaded,
                        "The daemon has too many handshakes in progress.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["maxConnections"] = _options.MaxConnections.ToString(
                                CultureInfo.InvariantCulture),
                        }));
                continue;
            }
            if (!EndpointPaths.UsesLoopbackRecord
                && DaemonPeerIdentity.Verify(socket) == PeerIdentityResult.Rejected)
            {
                Interlocked.Decrement(ref _pendingConnections);
                _ = RejectSocketAsync(
                    socket,
                    new ApiError(
                        DaemonErrorCodes.Unauthorized,
                        "The connecting user is not authorized for this daemon."));
                continue;
            }
            if (EndpointPaths.UsesLoopbackRecord)
            {
                try
                {
                    socket.NoDelay = true;
                }
                catch (SocketException)
                {
                    // NoDelay is an optimization; the connection remains valid without it.
                }
            }
            var session = new DaemonConnectionSession(this, socket, _options);
            RegisterSession(session);
            _ = session.RunAsync();
        }
    }

    private static async Task RejectSocketAsync(Socket socket, ApiError error)
    {
        try
        {
            using var stream = new NetworkStream(socket, ownsSocket: true);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try
            {
                await DaemonWireWriter.WriteFlushAsync(
                    stream,
                    DaemonFrameKind.Error,
                    0,
                    DaemonServerErrors.Bound(error),
                    cts.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException
                    or SocketException
                    or OperationCanceledException
                    or ObjectDisposedException)
            {
            }
        }
        catch (ObjectDisposedException)
        {
            try
            {
                socket.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private static void CleanupStale(DaemonEndpointPathInfo paths)
    {
        try
        {
            if (paths.UsesLoopbackRecord)
            {
                DaemonEndpointStore.DeleteEndpoint(paths.Endpoint);
            }
            else
            {
                if (File.Exists(paths.Endpoint))
                    File.Delete(paths.Endpoint);
                if (paths.TokenFile is { } tokenFile)
                    DaemonEndpointStore.DeleteToken(tokenFile);
            }
            if (File.Exists(paths.PidFile))
                File.Delete(paths.PidFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next bind or write reports the refusal rather than hiding it.
        }
    }

    private async Task ShutdownAsync(bool started)
    {
        Volatile.Write(ref _shuttingDown, 1);
        var graceSeconds = started ? Volatile.Read(ref _requestedGraceSeconds) : 0;
        var cancelActive = started && _requestedCancelActive;
        var deadline = Stopwatch.GetTimestamp()
            + (long)(TimeSpan.FromSeconds(graceSeconds).TotalSeconds * Stopwatch.Frequency);

        // 1. Stop accepting and scheduling immediately so stop probes observe the endpoint going
        // away and a due scheduled update cannot start new work during the active-operation grace.
        var listener = Interlocked.Exchange(ref _listener, null);
        listener?.Dispose();
        CancelDaemonToken();
        if (_acceptTask is { } acceptTask)
        {
            try
            {
                await acceptTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is TimeoutException
                    or OperationCanceledException
                    or ObjectDisposedException)
            {
            }
            _acceptTask = null;
        }

        // The listener is closed and no further connections can authenticate: retract the
        // endpoint/token publication now instead of leaving a hijackable window during the active
        // operation grace period. The startup lease still serializes a replacement daemon start.
        CleanupPublication();

        // 2. Mark sessions stopping, end their streams with StreamEnd, and stop new calls.
        var sessions = SnapshotSessions();
        if (started)
        {
            foreach (var session in sessions)
                session.BeginShutdown();
            if (cancelActive)
                await CancelActiveOperationsAsync(deadline).ConfigureAwait(false);
            await WaitForActiveOperationsAsync(deadline).ConfigureAwait(false);
        }

        // 3. Finish in-flight unary calls with a bounded error and close connections.
        if (sessions.Length > 0)
        {
            try
            {
                await Task.WhenAll(
                    sessions.Select(session => session.FinishShutdownAsync(_options.SessionCloseWait)))
                    .WaitAsync(_options.SessionCloseWait + TimeSpan.FromMilliseconds(250))
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is TimeoutException
                    or OperationCanceledException
                    or ObjectDisposedException
                    or IOException)
            {
            }
        }

        // 4. Release generations within the remaining budget. The host generation manager cancels
        // active work cooperatively and never blocks past its grace; scheduling was stopped above.
        var launcher = _launcher;
        if (launcher is not null && Interlocked.Exchange(ref _launcherDisposed, 1) == 0)
        {
            var remaining = Remaining(deadline);
            var hostGrace = remaining <= TimeSpan.Zero
                ? TimeSpan.Zero
                : remaining < _options.ShutdownGrace
                    ? remaining
                    : _options.ShutdownGrace;
            launcher.Generations.ShutdownGrace = CapShutdownGrace(hostGrace);
            try
            {
                await launcher.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A bounded shutdown never turns teardown into an unhandled crash.
            }
            _launcher = null;
        }
        if (_daemonCts is { } daemonCts)
        {
            try
            {
                daemonCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            daemonCts.Dispose();
            _daemonCts = null;
        }

        UnhookSignals();
        CleanupPublication();
        var lockFile = Interlocked.Exchange(ref _lock, null);
        lockFile?.Dispose();
    }

    private async Task CancelActiveOperationsAsync(long deadline)
    {
        var launcher = _launcher;
        if (launcher is null)
            return;
        var ids = launcher.Core.Operations.ActiveOperationIds();
        foreach (var id in ids)
        {
            if (Remaining(deadline) <= TimeSpan.Zero)
                break;
            try
            {
                var cancel = launcher.Core.Operations.CancelOperationAsync(id, CancellationToken.None);
                if (cancel.IsCompleted)
                    _ = cancel.Exception;
                else
                    _ = cancel.ContinueWith(
                        static completed => _ = completed.Exception,
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted
                            | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
            }
            catch (Exception exception) when (exception is ApiException or ObjectDisposedException)
            {
                // An operation that finished between the snapshot and the cancel is done.
            }
        }
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task WaitForActiveOperationsAsync(long deadline)
    {
        var launcher = _launcher;
        if (launcher is null)
            return;
        while (launcher.Core.Operations.ActiveOperationIds().Count > 0)
        {
            var remaining = Remaining(deadline);
            if (remaining <= TimeSpan.Zero)
                return;
            var delay = remaining < TimeSpan.FromMilliseconds(15)
                ? remaining
                : TimeSpan.FromMilliseconds(15);
            await Task.Delay(delay).ConfigureAwait(false);
        }
    }

    private void CleanupPublication()
    {
        if (Interlocked.Exchange(ref _cleanedPublication, 1) != 0)
            return;
        var paths = _paths;
        try
        {
            if (paths is null)
                return;
            if (_loopbackRecord is { } record)
                DaemonEndpointStore.DeleteEndpointIfOwned(paths.Endpoint, record);
            if (_tokenPath is { } tokenPath && _token is { } token)
                DaemonEndpointStore.DeleteTokenIfOwned(tokenPath, token);
            if (_boundSocket && File.Exists(paths.Endpoint))
                File.Delete(paths.Endpoint);
            if (_pid > 0)
                DaemonPidFile.DeleteIfOwned(paths.PidFile, _pid);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A stale file is replaced by the next start behind the startup lease.
        }
    }

    private void HookSignals()
    {
        _consoleCancel = (object? _, ConsoleCancelEventArgs eventArgs) =>
        {
            eventArgs.Cancel = true;
            RequestShutdown((int)_options.SignalGrace.TotalSeconds, cancelActive: false);
        };
        Console.CancelKeyPress += _consoleCancel;
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                _sigterm = PosixSignalRegistration.Create(
                    PosixSignal.SIGTERM,
                    context =>
                    {
                        context.Cancel = true;
                        RequestShutdown((int)_options.SignalGrace.TotalSeconds, cancelActive: false);
                    });
            }
            catch (Exception exception) when (
                exception is PlatformNotSupportedException
                    or IOException
                    or InvalidOperationException)
            {
            }
        }
    }

    private void UnhookSignals()
    {
        if (_consoleCancel is { } handler)
        {
            Console.CancelKeyPress -= handler;
            _consoleCancel = null;
        }
        _sigterm?.Dispose();
        _sigterm = null;
    }

    private void CancelDaemonToken()
    {
        if (_daemonCts is not { } daemonCts)
            return;
        try
        {
            daemonCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private DaemonConnectionSession[] SnapshotSessions()
    {
        lock (_sessionsGate)
            return _sessions.ToArray();
    }

    private static TimeSpan CapShutdownGrace(TimeSpan grace) =>
        grace < TimeSpan.Zero ? TimeSpan.Zero : grace;

    private static TimeSpan Remaining(long deadline)
    {
        var ticks = deadline - Stopwatch.GetTimestamp();
        return ticks <= 0
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(ticks / (double)Stopwatch.Frequency);
    }
}
