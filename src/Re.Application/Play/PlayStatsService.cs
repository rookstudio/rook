using System.Diagnostics;
using Re.Abi;
using Re.Product;

namespace Re.Application.Play;

/// <summary>The durable component shape of one play session. It is internal because the contract
/// a surface reads is <see cref="PlaySession"/>; the stored record only adds the owner facts the
/// crash reconciler needs.</summary>
[Component(SessionKind, 1)]
internal sealed record PlaySessionRecord(
    string SessionId,
    string GameId,
    string GameName,
    string? InstanceId,
    string? InstanceName,
    string? AccountId,
    string? Version,
    string? Loader,
    string Source,
    string Tracking,
    string State,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    long DurationSeconds,
    int? ProcessId,
    DateTimeOffset? ProcessStartedAt,
    int? OwnerProcessId,
    DateTimeOffset? OwnerProcessStartedAt,
    DateTimeOffset? LastHeartbeatAt,
    int? ExitCode,
    string? Error,
    bool NativeRichPresence = false)
{
    internal const string SessionKind = "play.session";
}

/// <summary>The durable aggregate for one game. A session terminal update adds its duration here
/// once; the session rows remain the audit trail.</summary>
[Component(GameKind, 1)]
internal sealed record PlayGameRecord(
    string GameId,
    string GameName,
    long TotalSeconds,
    int SessionCount,
    DateTimeOffset? FirstPlayedAt,
    DateTimeOffset? LastPlayedAt,
    long LastSessionSeconds,
    long LongestSessionSeconds)
{
    internal const string GameKind = "play.game";
}

/// <summary>The durable aggregate for one game instance or launch profile.</summary>
[Component(InstanceKind, 1)]
internal sealed record PlayInstanceRecord(
    string GameId,
    string InstanceId,
    string InstanceName,
    long TotalSeconds,
    int SessionCount,
    DateTimeOffset? LastPlayedAt)
{
    internal const string InstanceKind = "play.instance";
}

/// <summary>A one-time claim that makes session finalization idempotent across the launch child
/// and the daemon reconciler.</summary>
[Component(FinishKind, 1)]
internal sealed record PlayFinishRecord(string SessionId)
{
    internal const string FinishKind = "play.finish";
}

/// <summary>Registers the play-time components. The composition root calls this from the core
/// stats plugin; the tracker itself can be constructed before the host is built.</summary>
public static class PlayStatsComponents
{
    /// <summary>Declares every play-time component on a plugin builder.</summary>
    public static void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Component<PlaySessionRecord>();
        builder.Component<PlayGameRecord>();
        builder.Component<PlayInstanceRecord>();
        builder.Component<PlayFinishRecord>();
    }
}

/// <summary>Owns the durable play-time ledger: begin, heartbeat, finalize, aggregates and
/// reconciliation. It is the one writer every launch boundary uses, so a game module never grows
/// its own counter.</summary>
public sealed class PlayStatsService : IPlayStats, IPlayTracker
{
    private static readonly TimeSpan MaximumUnfinished = TimeSpan.FromHours(12);

    private readonly IStore _store;
    private readonly IStoreAtomic? _atomic;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates the service over the product store. The store's atomic capability is used
    /// when present; the in-process gate is the fallback for a plain store.</summary>
    public PlayStatsService(IStore store, TimeProvider? time = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _atomic = store as IStoreAtomic;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<PlaySession> BeginAsync(
        PlaySessionStart start, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentException.ThrowIfNullOrWhiteSpace(start.GameId);
        var now = _time.GetUtcNow();
        var sessionId = string.IsNullOrWhiteSpace(start.SessionId)
            ? Guid.NewGuid().ToString("N")
            : start.SessionId;
        var record = new PlaySessionRecord(
            sessionId,
            start.GameId,
            string.IsNullOrWhiteSpace(start.GameName) ? start.GameId : start.GameName,
            start.InstanceId,
            start.InstanceName,
            start.AccountId,
            start.Version,
            start.Loader,
            start.Source,
            start.Tracking,
            string.Equals(start.Tracking, PlayTrackingModes.External, StringComparison.Ordinal)
                ? PlaySessionStates.Running
                : PlaySessionStates.Starting,
            start.StartedAt ?? now,
            null,
            0,
            start.ProcessId,
            start.ProcessStartedAt,
            Environment.ProcessId,
            CurrentProcessStart(),
            now,
            null,
            null,
            start.NativeRichPresence);

        if (_atomic is not null)
        {
            var added = await _atomic.TryAddAsync(SessionKey(sessionId), record, ct)
                .ConfigureAwait(false);
            if (added.Written)
                return Map(record);
            var existing = await _store.GetAsync<PlaySessionRecord>(
                SessionKey(sessionId), ct).ConfigureAwait(false);
            if (existing is not null)
                return Map(existing);
        }
        else
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var existing = await _store.GetAsync<PlaySessionRecord>(
                    SessionKey(sessionId), ct).ConfigureAwait(false);
                if (existing is null)
                {
                    await _store.SetAsync(SessionKey(sessionId), record, ct).ConfigureAwait(false);
                    return Map(record);
                }

                return Map(existing);
            }
            finally
            {
                _gate.Release();
            }
        }

        // The store changed under the add; a second read is the honest answer.
        var current = await _store.GetAsync<PlaySessionRecord>(SessionKey(sessionId), ct)
            .ConfigureAwait(false);
        return Map(current ?? record);
    }

    /// <inheritdoc />
    public async Task<PlaySession?> AttachProcessAsync(
        string sessionId,
        int processId,
        DateTimeOffset? processStartedAt,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var updated = await MutateSessionAsync(
            sessionId,
            record => record.Running()
                ? record with
                {
                    ProcessId = processId,
                    ProcessStartedAt = processStartedAt,
                    State = PlaySessionStates.Running,
                    LastHeartbeatAt = _time.GetUtcNow(),
                }
                : record,
            ct).ConfigureAwait(false);
        return updated is null ? null : Map(updated);
    }

    /// <inheritdoc />
    public async Task HeartbeatAsync(string sessionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await MutateSessionAsync(
            sessionId,
            record => record.Running()
                ? record with { LastHeartbeatAt = _time.GetUtcNow() }
                : record,
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<PlaySession?> FinishAsync(
        string sessionId,
        PlaySessionFinish finish,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(finish);

        var current = await _store.GetAsync<PlaySessionRecord>(SessionKey(sessionId), ct)
            .ConfigureAwait(false);
        if (current is null)
            return null;
        if (!current.Running())
            return Map(current);

        var claimed = await TryClaimFinishAsync(sessionId, ct).ConfigureAwait(false);
        if (!claimed)
        {
            var existing = await _store.GetAsync<PlaySessionRecord>(SessionKey(sessionId), ct)
                .ConfigureAwait(false);
            return existing is null ? null : Map(existing);
        }

        current = await _store.GetAsync<PlaySessionRecord>(SessionKey(sessionId), ct)
            .ConfigureAwait(false) ?? current;
        if (!current.Running())
            return Map(current);

        var endedAt = finish.EndedAt ?? _time.GetUtcNow();
        var duration = finish.Duration ?? (endedAt - current.StartedAt);
        var seconds = Math.Max(0, (long)duration.TotalSeconds);
        var state = string.IsNullOrWhiteSpace(finish.State)
            ? finish.Successful ? PlaySessionStates.Exited : PlaySessionStates.Failed
            : finish.State;
        var terminal = current with
        {
            State = state,
            EndedAt = endedAt,
            DurationSeconds = seconds,
            ExitCode = finish.ExitCode,
            Error = finish.Error,
            LastHeartbeatAt = endedAt,
        };

        await _store.SetAsync(SessionKey(sessionId), terminal, ct).ConfigureAwait(false);
        if (finish.Started)
            await UpdateAggregatesAsync(terminal, ct).ConfigureAwait(false);
        return Map(terminal);
    }

    /// <inheritdoc />
    public async Task<PlaySession?> CurrentAsync(
        string? gameId = null, CancellationToken ct = default)
    {
        var running = await RunningAsync(ct).ConfigureAwait(false);
        return running.FirstOrDefault(session => string.IsNullOrWhiteSpace(gameId)
            || string.Equals(session.GameId, gameId, StringComparison.Ordinal));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default)
    {
        var sessions = new List<PlaySession>();
        await foreach (var (_, record) in _store.QueryAsync<PlaySessionRecord>(ct)
            .ConfigureAwait(false))
        {
            if (record.Running())
                sessions.Add(Map(record));
        }

        return sessions
            .OrderByDescending(session => session.StartedAt)
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<PlaySession?> RunningForAsync(
        string gameId,
        string? instanceId = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        PlaySessionRecord? newest = null;
        await foreach (var (_, record) in _store.QueryAsync<PlaySessionRecord>(ct)
            .ConfigureAwait(false))
        {
            if (!string.Equals(record.State, PlaySessionStates.Running, StringComparison.Ordinal)
                || !string.Equals(record.GameId, gameId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(instanceId)
                && !string.Equals(record.InstanceId, instanceId, StringComparison.Ordinal))
            {
                continue;
            }

            if (newest is null || record.StartedAt > newest.StartedAt)
                newest = record;
        }

        return newest is null ? null : Map(newest);
    }

    /// <inheritdoc />
    public async Task<PlaySession?> GetSessionAsync(
        string sessionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var record = await _store.GetAsync<PlaySessionRecord>(SessionKey(sessionId), ct)
            .ConfigureAwait(false);
        return record is null ? null : Map(record);
    }

    /// <inheritdoc />
    public async Task<PlaySessionList> SessionsAsync(
        PlaySessionQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Clamp(query.Limit, 1, 1_000);
        var sessions = new List<PlaySession>();
        await foreach (var (_, record) in _store.QueryAsync<PlaySessionRecord>(ct)
            .ConfigureAwait(false))
        {
            if (!string.IsNullOrWhiteSpace(query.GameId)
                && !string.Equals(record.GameId, query.GameId, StringComparison.Ordinal))
            {
                continue;
            }

            if (query.Since is { } since && record.StartedAt < since)
                continue;
            if (!query.IncludeRunning && record.Running())
                continue;
            sessions.Add(Map(record));
        }

        return new PlaySessionList(
            sessions.OrderByDescending(session => session.StartedAt).Take(limit).ToArray());
    }

    /// <inheritdoc />
    public async Task<GameStats?> GetGameAsync(
        string gameId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        var current = await CurrentAsync(gameId, ct).ConfigureAwait(false);
        var game = await _store.GetAsync<PlayGameRecord>(GameKey(gameId), ct)
            .ConfigureAwait(false);
        if (game is null)
        {
            return current is null
                ? null
                : new GameStats(
                    gameId,
                    current.GameName,
                    0,
                    0,
                    current.StartedAt,
                    current.StartedAt,
                    0,
                    0,
                    [])
                {
                    CurrentSession = current,
                };
        }

        var instanceStats = new List<PlayInstanceStats>();
        await foreach (var (_, instance) in _store.QueryAsync<PlayInstanceRecord>(ct)
            .ConfigureAwait(false))
        {
            if (string.Equals(instance.GameId, gameId, StringComparison.Ordinal))
                instanceStats.Add(Map(instance));
        }

        return new GameStats(
            game.GameId,
            game.GameName,
            game.TotalSeconds,
            game.SessionCount,
            game.FirstPlayedAt ?? current?.StartedAt,
            current is not null
                && (game.LastPlayedAt is null || current.StartedAt > game.LastPlayedAt)
                    ? current.StartedAt
                    : game.LastPlayedAt,
            game.LastSessionSeconds,
            game.LongestSessionSeconds,
            instanceStats.OrderByDescending(item => item.LastPlayedAt).ToArray())
        {
            CurrentSession = current,
        };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default)
    {
        var running = await RunningAsync(ct).ConfigureAwait(false);
        var currentByGame = running
            .GroupBy(session => session.GameId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var instancesByGame = new Dictionary<string, List<PlayInstanceStats>>(StringComparer.Ordinal);
        await foreach (var (_, instance) in _store.QueryAsync<PlayInstanceRecord>(ct)
            .ConfigureAwait(false))
        {
            if (!instancesByGame.TryGetValue(instance.GameId, out var instances))
                instancesByGame[instance.GameId] = instances = [];
            instances.Add(Map(instance));
        }

        var games = new List<GameStats>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var (_, record) in _store.QueryAsync<PlayGameRecord>(ct)
            .ConfigureAwait(false))
        {
            seen.Add(record.GameId);
            var instances = instancesByGame.GetValueOrDefault(record.GameId) ?? [];
            var current = currentByGame.GetValueOrDefault(record.GameId);
            games.Add(new GameStats(
                record.GameId,
                record.GameName,
                record.TotalSeconds,
                record.SessionCount,
                record.FirstPlayedAt ?? current?.StartedAt,
                current is not null
                    && (record.LastPlayedAt is null || current.StartedAt > record.LastPlayedAt)
                        ? current.StartedAt
                        : record.LastPlayedAt,
                record.LastSessionSeconds,
                record.LongestSessionSeconds,
                instances.OrderByDescending(item => item.LastPlayedAt).ToArray())
            {
                CurrentSession = current,
            });
        }

        foreach (var (gameId, current) in currentByGame)
        {
            if (seen.Contains(gameId))
                continue;
            games.Add(new GameStats(
                gameId,
                current.GameName,
                0,
                0,
                current.StartedAt,
                current.StartedAt,
                0,
                0,
                [])
            {
                CurrentSession = current,
            });
        }

        return games
            .OrderByDescending(game => game.CurrentSession?.StartedAt ?? game.LastPlayedAt)
            .ThenBy(game => game.GameName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default)
    {
        var games = await ListGamesAsync(ct).ConfigureAwait(false);
        var running = await RunningAsync(ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var today = now.UtcDateTime.Date;
        var week = today.AddDays(-6);
        var month = today.AddDays(-29);
        var sessions = await ReadAllSessionsAsync(ct).ConfigureAwait(false);
        long TotalSince(DateTime since) => sessions
            .Where(session => session.DurationSeconds > 0)
            .Sum(session =>
            {
                var start = session.StartedAt.UtcDateTime;
                var end = start.AddSeconds(session.DurationSeconds);
                var from = start < since ? since : start;
                return end <= from ? 0 : (long)(end - from).TotalSeconds;
            });
        return new PlayStatsSummary(
            games.Sum(game => game.TotalSeconds),
            TotalSince(today),
            TotalSince(week),
            TotalSince(month),
            games.Count,
            games.Sum(game => game.SessionCount),
            games,
            running);
    }

    /// <inheritdoc />
    public async Task<int> ReconcileAsync(CancellationToken ct = default)
    {
        var changed = 0;
        var now = _time.GetUtcNow();
        foreach (var session in await RunningAsync(ct).ConfigureAwait(false))
        {
            // External sessions are owned by the external watcher (process evidence and its
            // durable watch), not by this process's owner-pid rule; abandoning them here would
            // erase a watch that a restarted watcher can still reconcile.
            if (string.Equals(session.Tracking, PlayTrackingModes.External, StringComparison.Ordinal))
                continue;
            var state = await ClassifyAsync(session, now, ct).ConfigureAwait(false);
            if (state is null)
                continue;
            // A detached session has no heartbeat loop; its last observed liveness is the
            // reconciler's current pass. Using the begin heartbeat would record zero seconds.
            var endedAt = session.ProcessId is not null
                ? now
                : session.LastHeartbeatAt ?? now;
            if (endedAt < session.StartedAt)
                endedAt = session.StartedAt;
            var finished = await FinishAsync(
                session.SessionId,
                new PlaySessionFinish(
                    state,
                    EndedAt: endedAt,
                    Duration: endedAt - session.StartedAt,
                    Error: state == PlaySessionStates.Abandoned
                        ? "The process or its owner disappeared before a terminal event."
                        : "the process exited while the launcher was not observing it."),
                ct).ConfigureAwait(false);
            if (finished is not null)
                changed++;
        }

        return changed;
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken ct = default)
    {
        var sessions = await ReadKeysAsync<PlaySessionRecord>(ct).ConfigureAwait(false);
        var games = await ReadKeysAsync<PlayGameRecord>(ct).ConfigureAwait(false);
        var instances = await ReadKeysAsync<PlayInstanceRecord>(ct).ConfigureAwait(false);
        var finishes = await ReadKeysAsync<PlayFinishRecord>(ct).ConfigureAwait(false);
        foreach (var key in sessions)
            await _store.DeleteAsync<PlaySessionRecord>(key, ct).ConfigureAwait(false);
        foreach (var key in games)
            await _store.DeleteAsync<PlayGameRecord>(key, ct).ConfigureAwait(false);
        foreach (var key in instances)
            await _store.DeleteAsync<PlayInstanceRecord>(key, ct).ConfigureAwait(false);
        foreach (var key in finishes)
            await _store.DeleteAsync<PlayFinishRecord>(key, ct).ConfigureAwait(false);
    }

    private async Task<string?> ClassifyAsync(
        PlaySession session, DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (session.ProcessId is { } pid)
        {
            if (IsAlive(pid, session.ProcessStartedAt))
                return null;
            // A recorded pid that is gone is an observed exit, not an abandoned session: the game
            // ran and stopped while no supervisor was watching. Only a session with no pid and no
            // live owner is abandoned.
            return PlaySessionStates.Exited;
        }

        // A supervised launch has no game pid until it exits. Its owner is the command child that
        // waits for the game, so a live owner is enough evidence even for a very long session;
        // only a dead owner, or no owner fact at all, falls through to the age guard.
        var record = await _store.GetAsync<PlaySessionRecord>(
            SessionKey(session.SessionId), ct).ConfigureAwait(false);
        if (record?.OwnerProcessId is { } owner)
        {
            return IsAlive(owner, record.OwnerProcessStartedAt)
                ? null
                : PlaySessionStates.Abandoned;
        }

        return now - session.StartedAt > MaximumUnfinished
            ? PlaySessionStates.Abandoned
            : null;
    }

    private async Task UpdateAggregatesAsync(
        PlaySessionRecord session, CancellationToken ct)
    {
        var gameKey = GameKey(session.GameId);
        await UpdateOrAddAsync(
            gameKey,
            current => current with
            {
                GameName = session.GameName,
                TotalSeconds = current.TotalSeconds + session.DurationSeconds,
                SessionCount = current.SessionCount + 1,
                FirstPlayedAt = current.FirstPlayedAt ?? session.StartedAt,
                LastPlayedAt = Max(current.LastPlayedAt, session.StartedAt),
                LastSessionSeconds = session.DurationSeconds,
                LongestSessionSeconds = Math.Max(
                    current.LongestSessionSeconds, session.DurationSeconds),
            },
            () => new PlayGameRecord(
                session.GameId,
                session.GameName,
                session.DurationSeconds,
                1,
                session.StartedAt,
                session.StartedAt,
                session.DurationSeconds,
                session.DurationSeconds),
            ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(session.InstanceId))
            return;
        var instanceId = session.InstanceId!;
        var instanceKey = InstanceKey(session.GameId, instanceId);
        await UpdateOrAddAsync(
            instanceKey,
            current => current with
            {
                InstanceName = session.InstanceName ?? instanceId,
                TotalSeconds = current.TotalSeconds + session.DurationSeconds,
                SessionCount = current.SessionCount + 1,
                LastPlayedAt = Max(current.LastPlayedAt, session.StartedAt),
            },
            () => new PlayInstanceRecord(
                session.GameId,
                instanceId,
                session.InstanceName ?? instanceId,
                session.DurationSeconds,
                1,
                session.StartedAt),
            ct).ConfigureAwait(false);
    }

    private async Task<T> UpdateOrAddAsync<T>(
        EntityRef key,
        Func<T, T> update,
        Func<T> create,
        CancellationToken ct) where T : class
    {
        if (_atomic is not null)
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var result = await _atomic.UpdateAsync(key, update, ct).ConfigureAwait(false);
                if (result.Written)
                    return result.Value!;
                if (result.Status == StoreWriteStatus.Missing)
                {
                    var added = await _atomic.TryAddAsync(key, create(), ct)
                        .ConfigureAwait(false);
                    if (added.Written)
                        return added.Value!;
                    continue;
                }

                if (result.Status == StoreWriteStatus.TypeMismatch)
                    throw new InvalidOperationException(
                        $"The play aggregate at '{key.Kind}/{key.Id}' has another shape.");
            }

            throw new InvalidOperationException(
                $"The play aggregate at '{key.Kind}/{key.Id}' could not be updated.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await _store.GetAsync<T>(key, ct).ConfigureAwait(false);
            var next = current is null ? create() : update(current);
            await _store.SetAsync(key, next, ct).ConfigureAwait(false);
            return next;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> TryClaimFinishAsync(string sessionId, CancellationToken ct)
    {
        var key = FinishKey(sessionId);
        if (_atomic is not null)
        {
            var added = await _atomic.TryAddAsync(key, new PlayFinishRecord(sessionId), ct)
                .ConfigureAwait(false);
            return added.Written;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existing = await _store.GetAsync<PlayFinishRecord>(key, ct)
                .ConfigureAwait(false);
            if (existing is not null)
                return false;
            await _store.SetAsync(key, new PlayFinishRecord(sessionId), ct)
                .ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<PlaySessionRecord?> MutateSessionAsync(
        string sessionId,
        Func<PlaySessionRecord, PlaySessionRecord> update,
        CancellationToken ct)
    {
        var key = SessionKey(sessionId);
        if (_atomic is not null)
        {
            var result = await _atomic.UpdateAsync(key, update, ct).ConfigureAwait(false);
            return result.Written ? result.Value : null;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await _store.GetAsync<PlaySessionRecord>(key, ct)
                .ConfigureAwait(false);
            if (current is null)
                return null;
            var next = update(current);
            await _store.SetAsync(key, next, ct).ConfigureAwait(false);
            return next;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<PlaySession[]> ReadAllSessionsAsync(CancellationToken ct)
    {
        var sessions = new List<PlaySession>();
        await foreach (var (_, record) in _store.QueryAsync<PlaySessionRecord>(ct)
            .ConfigureAwait(false))
        {
            sessions.Add(Map(record));
        }

        return sessions.ToArray();
    }

    private async Task<EntityRef[]> ReadKeysAsync<T>(CancellationToken ct) where T : class
    {
        var keys = new List<EntityRef>();
        await foreach (var (entity, _) in _store.QueryAsync<T>(ct).ConfigureAwait(false))
            keys.Add(entity);
        return keys.ToArray();
    }

    private static bool IsAlive(int processId, DateTimeOffset? startedAt)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited)
                return false;
            if (startedAt is { } expected)
            {
                var actual = new DateTimeOffset(process.StartTime.ToUniversalTime());
                if (Math.Abs((actual - expected).TotalSeconds) > 3)
                    return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is
            ArgumentException or InvalidOperationException or NotSupportedException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static DateTimeOffset? CurrentProcessStart()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return new DateTimeOffset(process.StartTime.ToUniversalTime());
        }
        catch (Exception exception) when (exception is
            InvalidOperationException or NotSupportedException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static DateTimeOffset? Max(DateTimeOffset? left, DateTimeOffset value) =>
        left is null || left < value ? value : left;

    private static EntityRef SessionKey(string sessionId) =>
        new(PlaySessionRecord.SessionKind, sessionId);

    private static EntityRef GameKey(string gameId) =>
        new(PlayGameRecord.GameKind, gameId);

    private static EntityRef InstanceKey(string gameId, string instanceId) =>
        new(PlayInstanceRecord.InstanceKind, gameId + "\u001f" + instanceId);

    private static EntityRef FinishKey(string sessionId) =>
        new(PlayFinishRecord.FinishKind, sessionId);

    private static PlaySession Map(PlaySessionRecord record) => new(
        record.SessionId,
        record.GameId,
        record.GameName,
        record.InstanceId,
        record.InstanceName,
        record.AccountId,
        record.Version,
        record.Loader,
        record.Source,
        record.Tracking,
        record.State,
        record.StartedAt,
        record.EndedAt,
        record.DurationSeconds,
        record.ProcessId,
        record.ProcessStartedAt,
        record.LastHeartbeatAt,
        record.ExitCode,
        record.Error,
        record.NativeRichPresence);

    private static PlayInstanceStats Map(PlayInstanceRecord record) => new(
        record.InstanceId,
        record.InstanceName,
        record.TotalSeconds,
        record.SessionCount,
        record.LastPlayedAt);
}

internal static class PlaySessionRecordExtensions
{
    internal static bool Running(this PlaySessionRecord record) =>
        record.State is PlaySessionStates.Starting or PlaySessionStates.Running;
}
