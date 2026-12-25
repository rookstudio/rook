using Re.Product.Api;
using Rook.Desktop.Core.Common;

namespace Rook.Desktop.Core.Operations;

/// <summary>Bounded board of tracked operation sessions and the shell-level prompt queue. It starts
/// or reattaches watches, never keeps an outcome wait open for a live operation, enforces a live
/// session cap for the transport stream budget and releases watch streams on terminal state.</summary>
public sealed class OperationBoard : IAsyncDisposable
{
    private readonly IApplicationApi _api;
    private readonly OperationBoardOptions _options;
    private readonly object _gate = new();
    private readonly Dictionary<string, OperationSession> _sessions = new(StringComparer.Ordinal);
    private int _pendingStarts;
    private bool _disposed;

    /// <summary>Creates a board over the typed application API.</summary>
    public OperationBoard(IApplicationApi api, OperationBoardOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _options = options ?? new OperationBoardOptions();
        if (_options.MaxLiveSessions < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxLiveSessions must be positive.");
        if (_options.MaxRetainedSessions < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxRetainedSessions must be positive.");
        if (_options.ReconnectBaseDelay <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "ReconnectBaseDelay must be positive.");
        if (_options.ReconnectMaxDelay < _options.ReconnectBaseDelay)
            throw new ArgumentOutOfRangeException(nameof(options), "ReconnectMaxDelay must not be smaller than ReconnectBaseDelay.");
        if (_options.MaxReconnectAttempts < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxReconnectAttempts must not be negative.");
        if (_options.OutcomeReadTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "OutcomeReadTimeout must be positive.");
        PromptQueue = new PromptQueueViewModel();
    }

    /// <summary>Global prompt queue across all tracked operations.</summary>
    public PromptQueueViewModel PromptQueue { get; }

    /// <summary>Raised when any tracked session state changes.</summary>
    public event Action<OperationSession>? SessionChanged;

    /// <summary>Raised when a session applies an answerable prompt event.</summary>
    public event Action<OperationSession, PendingPrompt>? PromptAvailable;

    /// <summary>Raised when a prompt is removed after an accepted answer or stale refusal.</summary>
    public event Action<string, string>? PromptResolved;

    /// <summary>Raised when a session reaches a terminal event or terminal summary.</summary>
    public event Action<OperationSession>? Terminal;

    /// <summary>Raised when a session watch faults after bounded reconnect attempts.</summary>
    public event Action<OperationSession>? Faulted;

    /// <summary>All retained sessions (live and recently terminal) in recent-first order.</summary>
    public IReadOnlyList<OperationSession> Sessions
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Values
                    .OrderByDescending(session => session.RetainedAt)
                    .ThenBy(session => session.OperationId, StringComparer.Ordinal)
                    .ToArray();
            }
        }
    }

    /// <summary>Sessions that still occupy a live watch slot.</summary>
    public IReadOnlyList<OperationSession> ActiveSessions
    {
        get
        {
            lock (_gate)
                return _sessions.Values.Where(session => session.IsLive).ToArray();
        }
    }

    /// <summary>Number of currently occupied live watch slots plus in-flight starts.</summary>
    public int LiveCount
    {
        get
        {
            lock (_gate)
                return _sessions.Values.Count(session => session.IsLive) + _pendingStarts;
        }
    }

    /// <summary>Starts a new logical action with a stable idempotency key and tracks its operation.
    /// Capacity is reserved before the host start call, and tracking after a handle is returned is
    /// never abandoned because the caller's cancellation token fired. Reusing the same
    /// <see cref="OperationRequest{TResult}"/> after a transient failure retries with the same key.</summary>
    public async Task<OperationSession> StartAsync<TResult>(
        OperationRequest<TResult> request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        var reservation = ReserveOperationSlot();
        try
        {
            var handle = await request.StartAsync(ct).ConfigureAwait(false);
            return await TrackHandleCoreAsync(
                    handle,
                    request.IdempotencyKey,
                    reservation,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            reservation.Dispose();
        }
    }

    /// <summary>Convenience overload for one-off starts; the generated idempotency key is exposed on
    /// the returned session so a caller can explicitly retry the same key if needed.</summary>
    public Task<OperationSession> StartAsync<TResult>(
        Func<string, CancellationToken, Task<OperationHandle<TResult>>> start,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        StartAsync(new OperationRequest<TResult>(start, idempotencyKey), ct);

    /// <summary>Tracks a handle returned by an API start call. It never invokes
    /// <see cref="OperationHandle{T}.WaitAsync"/>; only the operation id and already-running flag
    /// are read before the event watch begins. Existing summary-first sessions are upgraded with
    /// this call's typed outcome reader.</summary>
    public async Task<OperationSession> TrackAsync<TResult>(
        OperationHandle<TResult> handle,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ct.ThrowIfCancellationRequested();
        Func<CancellationToken, Task<object?>> reader =
            token => ReadTypedOutcomeAsync<TResult>(handle.OperationId, token);
        OperationSession? existing;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _sessions.TryGetValue(handle.OperationId, out existing);
        }
        if (existing is not null)
        {
            existing.UpgradeTypedOutcomeReader(reader);
            return existing;
        }
        var reservation = ReserveOperationSlot();
        try
        {
            return await TrackHandleCoreAsync(handle, idempotencyKey, reservation, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            reservation.Dispose();
        }
    }

    /// <summary>Tracks a handle using a pre-reserved live slot. The caller owns the reservation
    /// and must dispose it after this call; a created session consumes the reservation.</summary>
    internal Task<OperationSession> TrackReservedAsync<TResult>(
        OperationHandle<TResult> handle,
        string? idempotencyKey,
        OperationBoardReservation reservation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(reservation);
        return TrackHandleCoreAsync(handle, idempotencyKey, reservation, ct);
    }

    /// <summary>Reserves one live watch slot before an effectful host start call so starting work
    /// cannot later fail the live-session cap. Throws <c>operation.track-limit</c> before any host
    /// effect when the board is full.</summary>
    internal OperationBoardReservation ReserveOperationSlot()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var live = _sessions.Values.Count(session => session.IsLive) + _pendingStarts;
            if (live >= _options.MaxLiveSessions)
                throw TrackLimitLocked();
            _pendingStarts++;
        }
        return new OperationBoardReservation(this);
    }

    /// <summary>Reads one operation's typed terminal outcome with the board's outcome timeout,
    /// used when a tracked session attached without a typed reader could not supply it.</summary>
    internal async Task<OperationOutcome<TResult>?> ReadOperationOutcomeAsync<TResult>(
        string operationId,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_options.OutcomeReadTimeout);
        return await _api.GetOperationOutcomeAsync<TResult>(operationId, timeout.Token)
            .ConfigureAwait(false);
    }

    /// <summary>Requests cooperative cancellation for an operation id that could not be attached
    /// as a session, so a tracking failure can still be reconciled against the host.</summary>
    internal Task<CancelResult> CancelUntrackedAsync(
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        return _api.CancelOperationAsync(operationId, ct);
    }

    internal void ReleaseReservedSlot()
    {
        lock (_gate)
        {
            if (_pendingStarts > 0)
                _pendingStarts--;
        }
    }

    /// <summary>Reattaches a retained operation listed after a client restart. Replay starts from
    /// sequence 0 to restore pending prompts and bounded logs; a trimmed history is marked and the
    /// session tails from the summary's last sequence. Reattached sessions read the typed outcome
    /// only when a typed overload or explicit reader is supplied.</summary>
    public Task<OperationSession> AttachExistingAsync(
        OperationSummary summary,
        CancellationToken ct = default) =>
        AttachExistingCoreAsync(summary, typedOutcomeReader: null, ct);

    /// <summary>Reattaches a retained operation with an explicit post-terminal typed outcome
    /// reader, for example when the caller knows the operation result type from its flow.</summary>
    public Task<OperationSession> AttachExistingAsync(
        OperationSummary summary,
        Func<CancellationToken, Task<object?>>? typedOutcomeReader,
        CancellationToken ct = default) =>
        AttachExistingCoreAsync(summary, typedOutcomeReader, ct);

    /// <summary>Reattaches a retained operation and reads its post-terminal outcome as
    /// <typeparamref name="TResult"/> through the typed application API.</summary>
    public Task<OperationSession> AttachExistingAsync<TResult>(
        OperationSummary summary,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return AttachExistingCoreAsync(
            summary,
            token => ReadTypedOutcomeAsync<TResult>(summary.OperationId, token),
            ct);
    }

    /// <summary>Reattaches every operation summary from one query page. Tracked operations have
    /// their pending prompt projection reconciled in place; new operations attach a watch and
    /// restore pending prompts into the board and global queue without duplicates.</summary>
    public async Task<IReadOnlyList<OperationSession>> AttachExistingAsync(
        Page<OperationSummary> page,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ct.ThrowIfCancellationRequested();
        var sessions = new List<OperationSession>(page.Items.Count);
        foreach (var summary in page.Items)
        {
            sessions.Add(
                await AttachExistingCoreAsync(summary, typedOutcomeReader: null, ct)
                    .ConfigureAwait(false));
        }
        return sessions;
    }

    private async Task<OperationSession> AttachExistingCoreAsync(
        OperationSummary summary,
        Func<CancellationToken, Task<object?>>? typedOutcomeReader,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ct.ThrowIfCancellationRequested();
        OperationSession session;
        var created = false;
        var createdTerminal = false;
        OperationSession? upgradeReader = null;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sessions.TryGetValue(summary.OperationId, out var existing))
            {
                session = existing;
                if (typedOutcomeReader is not null)
                    upgradeReader = existing;
            }
            else
            {
                var terminal = OperationEventReducer.IsTerminal(summary.Status);
                if (!terminal
                    && _sessions.Values.Count(item => item.IsLive) + _pendingStarts >= _options.MaxLiveSessions)
                {
                    throw TrackLimitLocked();
                }
                session = new OperationSession(
                    _api,
                    this,
                    summary.OperationId,
                    summary.Title,
                    summary.Kind,
                    summary.GameId,
                    summary.TargetId,
                    alreadyRunning: true,
                    idempotencyKey: summary.IdempotencyKey,
                    typedOutcomeReader,
                    _options);
                if (terminal)
                {
                    session.SeedTerminalSummaryState(summary);
                    createdTerminal = true;
                }
                _sessions[summary.OperationId] = session;
                TrimRetainedLocked();
                created = true;
            }
        }
        if (upgradeReader is not null && typedOutcomeReader is not null)
            upgradeReader.UpgradeTypedOutcomeReader(typedOutcomeReader);
        if (createdTerminal)
        {
            await session.CompleteSeededTerminalAsync(ct).ConfigureAwait(false);
            return session;
        }
        session.ReconcileSummaryPrompts(summary);
        if (created)
            session.Start();
        return session;
    }

    /// <summary>Returns the tracked session for an operation id, or null.</summary>
    public OperationSession? GetSession(string operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        lock (_gate)
            return _sessions.TryGetValue(operationId, out var session) ? session : null;
    }

    /// <summary>Answers one pending prompt on a tracked operation. Stale/not-found/finished
    /// refusals remove the prompt, refresh the operation summary and rethrow the typed refusal;
    /// invalid answers leave the prompt pending so the person can correct it.</summary>
    public Task<PromptAnswerResult> AnswerPromptAsync(
        string operationId,
        string promptId,
        PromptAnswer answer,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptId);
        ArgumentNullException.ThrowIfNull(answer);
        var session = RequireSession(operationId);
        return session.AnswerPromptAsync(promptId, answer, ct);
    }

    /// <summary>Explicitly requests cooperative cancellation for a tracked operation. Dispose or
    /// navigation never calls this.</summary>
    public Task<CancelResult> CancelAsync(string operationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        var session = RequireSession(operationId);
        return session.RequestCancelAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        OperationSession[] sessions;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            sessions = _sessions.Values.ToArray();
            _sessions.Clear();
        }
        foreach (var session in sessions)
            await session.DisposeAsync().ConfigureAwait(false);
        PromptQueue.Clear();
    }

    internal void NotifySessionChanged(OperationSession session) => SessionChanged?.Invoke(session);

    internal void NotifyPromptAvailable(OperationSession session, PendingPrompt prompt) =>
        PromptAvailable?.Invoke(session, prompt);

    internal void NotifyPromptResolved(string operationId, string promptId) =>
        PromptResolved?.Invoke(operationId, promptId);

    internal void NotifyTerminal(OperationSession session)
    {
        TrimRetained();
        Terminal?.Invoke(session);
    }

    internal void NotifyFaulted(OperationSession session)
    {
        TrimRetained();
        Faulted?.Invoke(session);
    }

    private async Task<OperationSession> TrackHandleCoreAsync<TResult>(
        OperationHandle<TResult> handle,
        string? idempotencyKey,
        OperationBoardReservation reservation,
        CancellationToken ct)
    {
        Func<CancellationToken, Task<object?>> reader =
            token => ReadTypedOutcomeAsync<TResult>(handle.OperationId, token);
        OperationSession? existing;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _sessions.TryGetValue(handle.OperationId, out existing);
        }
        if (existing is not null)
        {
            existing.UpgradeTypedOutcomeReader(reader);
            return existing;
        }

        var summary = await TryReadSummaryAsync(handle.OperationId, ct).ConfigureAwait(false);
        OperationSession session;
        var created = false;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sessions.TryGetValue(handle.OperationId, out existing))
            {
                session = existing;
            }
            else
            {
                var candidate = new OperationSession(
                    _api,
                    this,
                    handle.OperationId,
                    summary?.Title ?? handle.OperationId,
                    summary?.Kind ?? string.Empty,
                    summary?.GameId,
                    summary?.TargetId,
                    handle.AlreadyRunning,
                    idempotencyKey,
                    reader,
                    _options);
                if (!reservation.TryConsumeLocked(this))
                {
                    throw new InvalidOperationException(
                        "The operation tracking reservation is no longer active.");
                }
                _pendingStarts--;
                _sessions[handle.OperationId] = candidate;
                TrimRetainedLocked();
                session = candidate;
                created = true;
            }
        }
        if (!created)
            session.UpgradeTypedOutcomeReader(reader);
        if (summary is not null)
            session.ReconcileSummaryPrompts(summary);
        if (created)
            session.Start();
        return session;
    }

    private async Task<OperationSummary?> TryReadSummaryAsync(
        string operationId,
        CancellationToken ct)
    {
        try
        {
            return await _api.GetOperationAsync(operationId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (ApiException)
        {
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<object?> ReadTypedOutcomeAsync<TResult>(
        string operationId,
        CancellationToken ct) =>
        await _api.GetOperationOutcomeAsync<TResult>(operationId, ct).ConfigureAwait(false);

    private ApiException TrackLimitLocked() =>
        new(new ApiError(
            DesktopErrorCodes.OperationTrackLimit,
            "The maximum number of simultaneously watched live operations is already tracked.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["maxLive"] = _options.MaxLiveSessions.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }));

    private OperationSession RequireSession(string operationId)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(operationId, out var session))
                return session;
        }
        throw new ApiException(new ApiError(
            ApiErrorCodes.OperationNotFound,
            $"Operation '{operationId}' is not tracked by this board.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operationId"] = operationId,
            }));
    }

    private void TrimRetained()
    {
        lock (_gate)
            TrimRetainedLocked();
    }

    private void TrimRetainedLocked()
    {
        while (_sessions.Count > _options.MaxRetainedSessions)
        {
            var oldest = _sessions.Values
                .Where(session => session.IsTerminalOrFaulted)
                .OrderBy(session => session.RetainedAt)
                .ThenBy(session => session.OperationId, StringComparer.Ordinal)
                .FirstOrDefault();
            if (oldest is null)
                break;
            _sessions.Remove(oldest.OperationId);
        }
    }
}

/// <summary>One reserved live watch slot counted by <see cref="OperationBoard.LiveCount"/> until
/// either consumed by a newly tracked session or released. Disposal is idempotent and never
/// throws after the board is cleared.</summary>
internal sealed class OperationBoardReservation : IDisposable
{
    private OperationBoard? _board;

    internal OperationBoardReservation(OperationBoard board)
    {
        ArgumentNullException.ThrowIfNull(board);
        _board = board;
    }

    internal bool TryConsumeLocked(OperationBoard board) =>
        ReferenceEquals(Interlocked.Exchange(ref _board, null), board);

    public void Dispose()
    {
        var board = Interlocked.Exchange(ref _board, null);
        board?.ReleaseReservedSlot();
    }
}

/// <summary>Options for <see cref="OperationBoard"/> and its sessions.</summary>
public sealed record OperationBoardOptions
{
    /// <summary>Maximum simultaneously watched live operations. Daemon streams are 16 per
    /// connection in total, so multiple watchers are deliberately capped below that.</summary>
    public int MaxLiveSessions { get; init; } = 8;

    /// <summary>Maximum retained live plus terminal sessions in the board registry.</summary>
    public int MaxRetainedSessions { get; init; } = 32;

    /// <summary>Initial delay before reopening a dropped operation watch.</summary>
    public TimeSpan ReconnectBaseDelay { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>Upper bound for operation watch reconnect backoff.</summary>
    public TimeSpan ReconnectMaxDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Consecutive stream failures tolerated before the session faults.</summary>
    public int MaxReconnectAttempts { get; init; } = 5;

    /// <summary>Deadline for the single post-terminal typed outcome read.</summary>
    public TimeSpan OutcomeReadTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Bounded log/diagnostic/prompt limits applied by the reducer.</summary>
    public OperationLimits Limits { get; init; } = OperationLimits.Default;

    /// <summary>Clock used for observation timestamps and reconnect delays.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>A logical operation start holding one stable idempotency key for retries of the same
/// action. The callback receives that key directly.</summary>
public sealed class OperationRequest<TResult>
{
    private readonly Func<string, CancellationToken, Task<OperationHandle<TResult>>> _start;

    /// <summary>Creates a request with an explicit key or a fresh generated one.</summary>
    public OperationRequest(
        Func<string, CancellationToken, Task<OperationHandle<TResult>>> start,
        string? idempotencyKey = null)
    {
        ArgumentNullException.ThrowIfNull(start);
        _start = start;
        IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey)
            ? "act_" + Guid.NewGuid().ToString("n")
            : idempotencyKey.Trim();
    }

    /// <summary>The stable idempotency key sent on every retry of this request.</summary>
    public string IdempotencyKey { get; }

    /// <summary>Invokes the start callback with this request's key.</summary>
    public Task<OperationHandle<TResult>> StartAsync(CancellationToken ct = default) =>
        _start(IdempotencyKey, ct);
}
