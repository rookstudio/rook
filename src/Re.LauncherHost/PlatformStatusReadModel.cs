using Re.Abi;
using Re.Cli.Commands;
using Re.GameKit;
using Re.Product;

namespace Re.LauncherHost;

/// <summary>One game observation in a status snapshot. A failed inspection carries the error
/// instead of a status so the replay reproduces the same typed unavailable row the live read
/// produced.</summary>
internal sealed record PlatformStatusGameSnapshot(
    string Id,
    string DisplayName,
    GameStatus? Status,
    string? Error);

/// <summary>A host-owned observation of the live platform status read. It records origin, scope,
/// observation time, expiry, validation context, game status records and the play-time aggregates
/// the status projection overlays. It is never authority for launch, apply or any other effect.</summary>
internal sealed record PlatformStatusSnapshot(
    int SchemaVersion,
    string Origin,
    string Scope,
    DateTimeOffset ObservedAt,
    DateTimeOffset ExpiresAt,
    ReadModelValidationContext ValidationContext,
    IReadOnlyList<PlatformStatusGameSnapshot> Games,
    IReadOnlyList<GameStats> Stats);

internal enum PlatformStatusSnapshotKind
{
    Unknown,
    Fresh,
    Stale,
}

/// <summary>What the passive status renderer should say about the snapshot it read.</summary>
internal sealed record PlatformStatusSnapshotState(
    PlatformStatusSnapshotKind Kind,
    PlatformStatusSnapshot? Snapshot,
    string? Reason,
    DateTimeOffset Now);

/// <summary>Builds the read-only status source the existing status formatter renders. A snapshot
/// source never references the live registry, a provider or a module load context: it answers
/// only from the stored records.</summary>
internal sealed record PlatformStatusReadModelSource(
    PlatformStatusSource Source,
    PlatformStatusSnapshotState State)
{
    internal static PlatformStatusReadModelSource Create(
        PlatformStatusSnapshot? snapshot,
        string? readError,
        DateTimeOffset now,
        ReadModelCompatibility expected)
    {
        var reference = now.ToUniversalTime();
        string? incompatibility = null;
        if (snapshot is not null
            && !ReadModelCompatibilityRules.ValidateCompatibility(
                snapshot.Scope,
                snapshot.ValidationContext,
                expected,
                out incompatibility))
        {
            snapshot = null;
        }
        if (snapshot is null)
        {
            var reason = !string.IsNullOrWhiteSpace(incompatibility)
                ? incompatibility!
                : string.IsNullOrWhiteSpace(readError)
                    ? "No status snapshot has been published."
                    : readError!;
            var empty = new PlatformStatusSource(
                new SnapshotGameStatusRegistry([]),
                new SnapshotPlayStats([]));
            return new(
                empty,
                new PlatformStatusSnapshotState(
                    PlatformStatusSnapshotKind.Unknown, null, reason, reference));
        }

        var kind = StaticReadModelStore.IsPlatformStatusStale(snapshot, reference)
            ? PlatformStatusSnapshotKind.Stale
            : PlatformStatusSnapshotKind.Fresh;
        var source = new PlatformStatusSource(
            new SnapshotGameStatusRegistry(snapshot.Games),
            new SnapshotPlayStats(snapshot.Stats));
        return new(
            source,
            new PlatformStatusSnapshotState(kind, snapshot, null, reference));
    }
}

/// <summary>A read-only registry over stored status observations. Registration and provider
/// mutations are refused; a read never invokes external code.</summary>
internal sealed class SnapshotGameStatusRegistry : IGameStatusRegistry
{
    private readonly IGameStatus[] _games;

    internal SnapshotGameStatusRegistry(IReadOnlyList<PlatformStatusGameSnapshot> games)
    {
        ArgumentNullException.ThrowIfNull(games);
        _games = games.Select(game => (IGameStatus)new SnapshotGameStatus(game)).ToArray();
    }

    public long Revision => 1;

    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    public void Add(IGameStatus game) =>
        throw new NotSupportedException("A snapshot status registry is read-only.");

    public IPluginAttachment Register(IGameStatus game) =>
        throw new NotSupportedException("A snapshot status registry is read-only.");

    public void AddProvider(IGameStatusProvider provider) =>
        throw new NotSupportedException("A snapshot status registry does not invoke providers.");

    public bool Remove(string gameId) =>
        throw new NotSupportedException("A snapshot status registry is read-only.");

    public bool RemoveProvider(IGameStatusProvider provider) =>
        throw new NotSupportedException("A snapshot status registry is read-only.");

    public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<IGameStatus>>(_games);

    public IReadOnlyList<GameStatusConflict> ListConflicts() => [];

    public IReadOnlyCollection<string> StaticIds =>
        _games.Select(game => game.Id).ToArray();

    private sealed class SnapshotGameStatus(PlatformStatusGameSnapshot record) : IGameStatus
    {
        public string Id => record.Id;

        public string DisplayName => record.DisplayName;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default)
        {
            if (record.Error is not null)
                throw new InvalidOperationException(record.Error);
            return Task.FromResult(record.Status!);
        }
    }
}

/// <summary>Stored play-time aggregates replayed by the status projection without opening the
/// product database or reading the live ledger.</summary>
internal sealed class SnapshotPlayStats : IPlayStats
{
    private readonly IReadOnlyList<GameStats> _games;

    internal SnapshotPlayStats(IReadOnlyList<GameStats> games)
    {
        ArgumentNullException.ThrowIfNull(games);
        _games = games;
    }

    public Task<PlaySession?> CurrentAsync(string? gameId = null, CancellationToken ct = default) =>
        Task.FromResult<PlaySession?>(null);

    public Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PlaySession>>([]);

    public Task<PlaySession?> RunningForAsync(
        string gameId, string? instanceId = null, CancellationToken ct = default) =>
        Task.FromResult<PlaySession?>(null);

    public Task<PlaySession?> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
        Task.FromResult<PlaySession?>(null);

    public Task<PlaySessionList> SessionsAsync(
        PlaySessionQuery query, CancellationToken ct = default) =>
        Task.FromResult(new PlaySessionList([]));

    public Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default) =>
        Task.FromResult(_games.FirstOrDefault(game =>
            string.Equals(game.GameId, gameId, StringComparison.Ordinal)));

    public Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default) =>
        Task.FromResult(_games);

    public Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default) =>
        Task.FromResult(new PlayStatsSummary(
            _games.Sum(game => game.TotalSeconds),
            0,
            0,
            0,
            _games.Count,
            _games.Sum(game => game.SessionCount),
            _games,
            []));

    public Task<int> ReconcileAsync(CancellationToken ct = default) => Task.FromResult(0);

    public Task ClearAsync(CancellationToken ct = default) =>
        throw new NotSupportedException("A snapshot status source is read-only.");
}

/// <summary>Publishes host-owned status observations through the bounded atomic store. A write
/// failure is an optimization miss, never a command failure.</summary>
internal sealed class PlatformStatusReadModelPublisher
{
    internal const string ActiveStatusOrigin = "active-status";
    internal static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(15);

    private readonly StaticReadModelStore _store;
    private readonly string _origin;
    private readonly string _scope;
    private readonly ReadModelValidationContext _validationContext;
    private readonly TimeSpan _ttl;
    private readonly Func<DateTimeOffset> _clock;

    internal PlatformStatusReadModelPublisher(
        StaticReadModelStore store,
        string origin,
        string scope,
        ReadModelValidationContext validationContext,
        TimeSpan? ttl = null,
        Func<DateTimeOffset>? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        _origin = origin;
        _scope = scope;
        _validationContext = validationContext
            ?? throw new ArgumentNullException(nameof(validationContext));
        _ttl = ttl ?? DefaultTtl;
        if (_ttl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ttl), "A status snapshot TTL must be positive.");
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    internal StaticReadModelStore Store => _store;

    /// <summary>Records one completed live status read. Returns false when the snapshot could not
    /// be validated, bounded or written; the caller keeps rendering its live answer.</summary>
    internal bool Publish(
        IReadOnlyList<PlatformStatusGameSnapshot> games,
        IReadOnlyList<GameStats> stats)
    {
        ArgumentNullException.ThrowIfNull(games);
        ArgumentNullException.ThrowIfNull(stats);
        try
        {
            var observedAt = _clock().ToUniversalTime();
            var snapshot = new PlatformStatusSnapshot(
                StaticReadModelStore.PlatformStatusSchemaVersion,
                _origin,
                _scope,
                observedAt,
                observedAt.Add(_ttl),
                _validationContext,
                games.ToArray(),
                stats.ToArray());
            _store.WritePlatformStatus(snapshot);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException
            and not OperationCanceledException)
        {
            return false;
        }
    }
}
