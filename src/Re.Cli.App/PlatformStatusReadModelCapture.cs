using Re.Abi;
using Re.Cli.Commands;
using Re.Product;

namespace Re.Cli.App;

/// <summary>Records the inputs of one live status projection and publishes the snapshot once every
/// game returned by the live registry has finished inspecting. A game that fails is recorded with
/// its error so the passive replay keeps the same typed unavailable row.</summary>
internal sealed class PlatformStatusReadCapture
{
    private readonly PlatformStatusReadModelPublisher _publisher;
    private readonly Lock _gate = new();
    private PlatformStatusGameSnapshot?[] _slots = [];
    private IReadOnlyList<GameStats> _stats = [];
    private bool _started;
    private bool _published;
    private bool _aborted;

    internal PlatformStatusReadCapture(PlatformStatusReadModelPublisher publisher) =>
        _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));

    internal IReadOnlyList<IGameStatus> Begin(IReadOnlyList<IGameStatus> games)
    {
        ArgumentNullException.ThrowIfNull(games);
        if (games.Count > PlatformStatusReadModelStore.MaximumGames)
        {
            lock (_gate)
                _aborted = true;
            return games;
        }

        if (games.Count == 0)
        {
            lock (_gate)
            {
                if (_aborted)
                    return [];
                _aborted = false;
                _started = true;
                _published = true;
                _slots = [];
                _stats = [];
            }
            _publisher.Publish([], []);
            return [];
        }

        lock (_gate)
        {
            if (_aborted)
                return games;
            if (_started && !_published)
                return games;
            _aborted = false;
            _started = true;
            _published = false;
            _slots = new PlatformStatusGameSnapshot?[games.Count];
            _stats = [];
        }

        var wrapped = new IGameStatus[games.Count];
        for (var index = 0; index < games.Count; index++)
            wrapped[index] = new RecordingGameStatus(games[index], index, this);
        return wrapped;
    }

    internal void RecordStats(IReadOnlyList<GameStats> stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        lock (_gate)
            _stats = stats;
    }

    internal void Complete(
        int index,
        string id,
        string displayName,
        GameStatus? status,
        string? error)
    {
        PlatformStatusGameSnapshot[]? ready = null;
        IReadOnlyList<GameStats> stats = [];
        lock (_gate)
        {
            if (_aborted || _published || index < 0 || index >= _slots.Length)
                return;
            _slots[index] = status is not null
                ? new PlatformStatusGameSnapshot(status.Id, status.DisplayName, status, null)
                : new PlatformStatusGameSnapshot(
                    id,
                    displayName,
                    null,
                    string.IsNullOrWhiteSpace(error) ? "inspection failed" : error);
            for (var slot = 0; slot < _slots.Length; slot++)
            {
                if (_slots[slot] is null)
                    return;
            }
            _published = true;
            ready = new PlatformStatusGameSnapshot[_slots.Length];
            for (var slot = 0; slot < ready.Length; slot++)
                ready[slot] = _slots[slot]!;
            stats = _stats;
        }

        if (ready is not null)
            _publisher.Publish(ready, stats);
    }

    internal void Abort()
    {
        lock (_gate)
        {
            _aborted = true;
            _slots = [];
        }
    }

    internal static PlatformStatusSource CreateSource(
        IGameStatusRegistry games,
        IPlayStats? stats,
        PlatformStatusReadModelPublisher publisher)
    {
        ArgumentNullException.ThrowIfNull(games);
        ArgumentNullException.ThrowIfNull(publisher);
        var capture = new PlatformStatusReadCapture(publisher);
        return new PlatformStatusSource(
            new RecordingGameStatusRegistry(games, capture),
            stats is null ? null : new RecordingPlayStats(stats, capture));
    }

    private sealed class RecordingGameStatus(
        IGameStatus inner,
        int index,
        PlatformStatusReadCapture capture) : IGameStatus
    {
        public string Id => inner.Id;

        public string DisplayName => inner.DisplayName;

        public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
        {
            try
            {
                var status = await inner.InspectAsync(ct).ConfigureAwait(false);
                capture.Complete(index, inner.Id, inner.DisplayName, status, null);
                return status;
            }
            catch (OperationCanceledException)
            {
                capture.Abort();
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                capture.Complete(index, inner.Id, inner.DisplayName, null, exception.Message);
                throw;
            }
        }
    }

    private sealed class RecordingGameStatusRegistry(
        IGameStatusRegistry live,
        PlatformStatusReadCapture capture) : IGameStatusRegistry
    {
        public long Revision => live.Revision;

        public event EventHandler? Changed
        {
            add => live.Changed += value;
            remove => live.Changed -= value;
        }

        public void Add(IGameStatus game) => live.Add(game);

        public IPluginAttachment Register(IGameStatus game) => live.Register(game);

        public void AddProvider(IGameStatusProvider provider) => live.AddProvider(provider);

        public bool Remove(string gameId) => live.Remove(gameId);

        public bool RemoveProvider(IGameStatusProvider provider) => live.RemoveProvider(provider);

        public async Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
        {
            var games = await live.ListAsync(ct).ConfigureAwait(false) ?? [];
            return capture.Begin(games);
        }

        public IReadOnlyList<GameStatusConflict> ListConflicts() => live.ListConflicts();

        public IReadOnlyCollection<string> StaticIds => live.StaticIds;
    }

    private sealed class RecordingPlayStats(
        IPlayStats live,
        PlatformStatusReadCapture capture) : IPlayStats
    {
        public Task<PlaySession?> CurrentAsync(string? gameId = null, CancellationToken ct = default) =>
            live.CurrentAsync(gameId, ct);

        public Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default) =>
            live.RunningAsync(ct);

        public Task<PlaySession?> RunningForAsync(
            string gameId, string? instanceId = null, CancellationToken ct = default) =>
            live.RunningForAsync(gameId, instanceId, ct);

        public Task<PlaySession?> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            live.GetSessionAsync(sessionId, ct);

        public Task<PlaySessionList> SessionsAsync(
            PlaySessionQuery query, CancellationToken ct = default) =>
            live.SessionsAsync(query, ct);

        public Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default) =>
            live.GetGameAsync(gameId, ct);

        public async Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default)
        {
            var games = await live.ListGamesAsync(ct).ConfigureAwait(false) ?? [];
            capture.RecordStats(games);
            return games;
        }

        public Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default) =>
            live.SummaryAsync(ct);

        public Task<int> ReconcileAsync(CancellationToken ct = default) =>
            live.ReconcileAsync(ct);

        public Task ClearAsync(CancellationToken ct = default) => live.ClearAsync(ct);
    }
}
