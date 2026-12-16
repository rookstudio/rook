using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Cli.Commands;
using Re.GameKit;
using Re.Platform.Local;
using Re.Product;

namespace Re.Cli.App;

/// <summary>The validation context recorded beside one status snapshot: which build and catalog
/// produced the observations. A reader can reject a snapshot from an incompatible build without
/// loading any module or opening product.db.</summary>
internal sealed record PlatformStatusValidationContext(
    string ProductVersion,
    string ModuleContractVersion,
    string? CatalogGeneration,
    string? TrustMode);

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
    PlatformStatusValidationContext ValidationContext,
    IReadOnlyList<PlatformStatusGameSnapshot> Games,
    IReadOnlyList<GameStats> Stats);

/// <summary>The bounded, atomically written host store for the platform status read model. It
/// lives under the profile's catalog store beside the module catalog, outside product.db and the
/// legacy module/install roots, so a passive status query reads one file and nothing else.</summary>
internal sealed class PlatformStatusReadModelStore
{
    internal const int CurrentSchemaVersion = 1;
    internal const string SnapshotFileName = "platform-status.json";
    internal const int MaximumSnapshotBytes = 8 * 1024 * 1024;
    internal const int MaximumGames = 4096;

    private static readonly JsonSerializerOptions Json = CreateJsonOptions();

    private readonly string _root;

    internal PlatformStatusReadModelStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
    }

    internal static PlatformStatusReadModelStore ForPaths(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new PlatformStatusReadModelStore(
            Path.Combine(paths.Data, "catalog", "v1", "read-models"));
    }

    internal static string ScopeFor(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!string.IsNullOrWhiteSpace(paths.ProfileRoot))
            return "profile:" + Path.GetFullPath(paths.ProfileRoot);
        if (!string.IsNullOrWhiteSpace(paths.PortableRoot))
            return "portable:" + Path.GetFullPath(paths.PortableRoot);
        return "user";
    }

    internal string Root => _root;
    internal string SnapshotPath => Path.Combine(_root, SnapshotFileName);

    /// <summary>Reads the current snapshot when it exists, is within the byte bound and validates.
    /// A missing, corrupt or incompatible document is an explicit miss; nothing is created or
    /// modified on this path.</summary>
    internal bool TryRead(out PlatformStatusSnapshot? snapshot, out string? error)
    {
        snapshot = null;
        error = null;
        if (!File.Exists(SnapshotPath))
        {
            error = "No status snapshot has been published.";
            return false;
        }

        try
        {
            var bytes = RegularFile.ReadAllBytes(SnapshotPath, MaximumSnapshotBytes);
            PlatformStatusSnapshot? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<PlatformStatusSnapshot>(bytes, Json);
            }
            catch (JsonException exception)
            {
                error = $"Status snapshot is corrupt: {exception.Message}";
                return false;
            }
            catch (NotSupportedException exception)
            {
                error = $"Status snapshot is not supported: {exception.Message}";
                return false;
            }

            if (parsed is null)
            {
                error = "Status snapshot is empty.";
                return false;
            }
            if (!Validate(parsed, out var validationError))
            {
                error = validationError;
                return false;
            }
            snapshot = parsed;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException)
        {
            error = $"Status snapshot could not be read: {exception.Message}";
            return false;
        }
    }

    /// <summary>Atomically replaces the snapshot. Bounded envelope, sibling temporary file and one
    /// rename: a reader never sees a partial document, and a writer that exceeds the bound fails
    /// before touching the destination.</summary>
    internal void Write(PlatformStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Validate(snapshot, out var validationError))
            throw new ArgumentException(validationError, nameof(snapshot));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, Json);
        if (bytes.Length > MaximumSnapshotBytes)
        {
            throw new InvalidOperationException(
                $"Status snapshot is {bytes.Length} bytes, above the {MaximumSnapshotBytes}-byte limit.");
        }
        var directory = Path.GetDirectoryName(SnapshotPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        AtomicFile.Write(SnapshotPath, bytes);
    }

    internal static bool Validate(PlatformStatusSnapshot snapshot, out string error)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.SchemaVersion != CurrentSchemaVersion)
        {
            error = $"Status snapshot schema {snapshot.SchemaVersion} is unsupported.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(snapshot.Origin))
        {
            error = "Status snapshot has no origin.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(snapshot.Scope))
        {
            error = "Status snapshot has no scope.";
            return false;
        }
        if (snapshot.ObservedAt == default || snapshot.ExpiresAt == default)
        {
            error = "Status snapshot has no observation or expiry time.";
            return false;
        }
        if (snapshot.ExpiresAt <= snapshot.ObservedAt)
        {
            error = "Status snapshot expiry must be after its observation time.";
            return false;
        }
        if (snapshot.ValidationContext is null
            || string.IsNullOrWhiteSpace(snapshot.ValidationContext.ProductVersion)
            || string.IsNullOrWhiteSpace(snapshot.ValidationContext.ModuleContractVersion))
        {
            error = "Status snapshot has no validation context.";
            return false;
        }
        if (snapshot.Games is null || snapshot.Games.Count > MaximumGames)
        {
            error = "Status snapshot game list is missing or too large.";
            return false;
        }
        foreach (var game in snapshot.Games)
        {
            if (game is null)
            {
                error = "Status snapshot contains a null game record.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(game.Id) || string.IsNullOrWhiteSpace(game.DisplayName))
            {
                error = "Status snapshot game record has no id or display name.";
                return false;
            }
            if (game.Status is null && string.IsNullOrWhiteSpace(game.Error))
            {
                error = $"Status snapshot game '{game.Id}' has neither a status nor an error.";
                return false;
            }
            if (game.Status is not null && game.Error is not null)
            {
                error = $"Status snapshot game '{game.Id}' has both a status and an error.";
                return false;
            }
            if (game.Status is not null
                && (string.IsNullOrWhiteSpace(game.Status.Id)
                    || string.IsNullOrWhiteSpace(game.Status.DisplayName)))
            {
                error = $"Status snapshot game '{game.Id}' has an invalid status record.";
                return false;
            }
        }
        if (snapshot.Stats is null || snapshot.Stats.Count > MaximumGames)
        {
            error = "Status snapshot stats list is missing or too large.";
            return false;
        }
        foreach (var stats in snapshot.Stats)
        {
            if (stats is null)
            {
                error = "Status snapshot contains a null stats record.";
                return false;
            }
        }
        error = string.Empty;
        return true;
    }

    /// <summary>The age of an observation at a reference time, never negative for clock skew.</summary>
    internal static TimeSpan Age(PlatformStatusSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var age = now.ToUniversalTime() - snapshot.ObservedAt.ToUniversalTime();
        return age < TimeSpan.Zero ? TimeSpan.Zero : age;
    }

    /// <summary>True when a snapshot is at or past its expiry.</summary>
    internal static bool IsStale(PlatformStatusSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return now.ToUniversalTime() >= snapshot.ExpiresAt.ToUniversalTime();
    }

    /// <summary>A compact human age for stale and unknown status output.</summary>
    internal static string FormatAge(TimeSpan age)
    {
        if (age < TimeSpan.Zero)
            age = TimeSpan.Zero;
        if (age < TimeSpan.FromSeconds(1))
            return "just now";
        if (age < TimeSpan.FromMinutes(1))
            return $"{(int)age.TotalSeconds}s ago";
        if (age < TimeSpan.FromHours(1))
            return $"{(int)age.TotalMinutes}m ago";
        if (age < TimeSpan.FromDays(1))
        {
            var hours = (int)age.TotalHours;
            var minutes = age.Minutes;
            return minutes == 0 ? $"{hours}h ago" : $"{hours}h {minutes}m ago";
        }
        var days = (int)age.TotalDays;
        var remainingHours = age.Hours;
        return remainingHours == 0
            ? $"{days}d ago"
            : $"{days}d {remainingHours}h ago";
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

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
        DateTimeOffset now)
    {
        var reference = now.ToUniversalTime();
        if (snapshot is null)
        {
            var reason = string.IsNullOrWhiteSpace(readError)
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

        var kind = PlatformStatusReadModelStore.IsStale(snapshot, reference)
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

    private readonly PlatformStatusReadModelStore _store;
    private readonly string _origin;
    private readonly string _scope;
    private readonly PlatformStatusValidationContext _validationContext;
    private readonly TimeSpan _ttl;
    private readonly Func<DateTimeOffset> _clock;

    internal PlatformStatusReadModelPublisher(
        PlatformStatusReadModelStore store,
        string origin,
        string scope,
        PlatformStatusValidationContext validationContext,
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

    internal PlatformStatusReadModelStore Store => _store;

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
                PlatformStatusReadModelStore.CurrentSchemaVersion,
                _origin,
                _scope,
                observedAt,
                observedAt.Add(_ttl),
                _validationContext,
                games.ToArray(),
                stats.ToArray());
            _store.Write(snapshot);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException
            and not OperationCanceledException)
        {
            return false;
        }
    }
}
