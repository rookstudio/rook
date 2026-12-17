using Re.Abi;
using Re.Product.Api;

namespace Re.Product;

/// <summary>The live registry a composition seeds before modules load. Static contributions and
/// dynamic providers are kept separately so an external source can be added or removed without
/// disturbing module-owned entries, and every read flattens both into a fresh snapshot.</summary>
public sealed class GameStatusRegistry : IGameStatusRegistry
{
    private const string GamesListOperation = "games.list";
    private const string SandboxUnavailable = "sandbox.unavailable";
    private readonly Lock _gate = new();
    private readonly ProviderRegistry<string, IGameStatus> _games =
        new(StringComparer.Ordinal, ProviderConflictPolicy.FirstWins);
    private readonly ProviderRegistry<IGameStatusProvider, IGameStatusProvider> _providers =
        new(ReferenceEqualityComparer.Instance, ProviderConflictPolicy.FirstWins);
    private readonly Dictionary<IGameStatusProvider, ProviderOwnership> _providerOwners =
        new(ReferenceEqualityComparer.Instance);
    private Action<object, string>? _contributionAuthorizer;
    private IReadOnlyList<GameStatusConflict> _conflicts = [];
    private long _revision;

    private readonly record struct ProviderOwnership(string ModuleId, bool Isolated);

    private readonly record struct ProviderSnapshot(
        IGameStatusProvider Provider,
        ProviderOwnership? Ownership);

    /// <inheritdoc />
    public long Revision
    {
        get
        {
            lock (_gate)
                return _revision;
        }
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public void Add(IGameStatus game) => Register(game);

    /// <inheritdoc />
    public IPluginAttachment Register(IGameStatus game)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(game.Id);

        var handle = _games.Register(game.Id, game);
        EventHandler? changed;
        lock (_gate)
        {
            // FirstWins keeps the first registration and returns an inactive handle for a duplicate.
            // That is not a mutation: the revision stays put, but the collision remains visible
            // through ListConflicts so a composition fault is never silent.
            if (!handle.IsActive)
            {
                _conflicts = [.. _conflicts, new GameStatusConflict(game.Id, "static", "static")];
                return handle;
            }
            _revision++;
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
        return handle;
    }

    /// <inheritdoc />
    public void AddProvider(IGameStatusProvider provider) =>
        AddProviderCore(provider, ownership: null);

    /// <summary>Registers a provider together with the module ownership and execution mode the
    /// loader recorded for it. Isolated providers are refused before their code runs.</summary>
    internal void AddProviderWithOwner(
        IGameStatusProvider provider,
        string moduleId,
        bool isolated)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        AddProviderCore(provider, new ProviderOwnership(moduleId, isolated));
    }

    private void AddProviderCore(IGameStatusProvider provider, ProviderOwnership? ownership)
    {
        ArgumentNullException.ThrowIfNull(provider);

        EventHandler? changed;
        lock (_gate)
        {
            // Providers are keyed by reference identity, so registering the same instance twice is
            // a no-op and the first registration keeps its position.
            if (!_providers.Register(provider, provider).IsActive)
                return;
            if (ownership is { } owner)
                _providerOwners[provider] = owner;
            else
                _providerOwners.Remove(provider);
            _revision++;
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Binds the generation placement gate so every provider and provider-returned game
    /// is authorized before its code can run anywhere this registry is read.</summary>
    internal void ConfigureContributionAuthorization(Action<object, string>? authorizer)
    {
        lock (_gate)
            _contributionAuthorizer = authorizer;
    }

    /// <inheritdoc />
    public bool Remove(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return false;

        EventHandler? changed;
        lock (_gate)
        {
            if (!_games.Remove(gameId))
                return false;
            _revision++;
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <inheritdoc />
    public bool RemoveProvider(IGameStatusProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        EventHandler? changed;
        lock (_gate)
        {
            if (!_providers.Remove(provider))
                return false;
            _providerOwners.Remove(provider);
            _revision++;
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
    {
        IGameStatus[] games;
        ProviderSnapshot[] providers;
        Action<object, string>? authorizer;
        lock (_gate)
        {
            // A snapshot keeps a provider added during the read from changing the enumeration, and
            // puts every provider query on the same revision as the static copy. Both keyed sets
            // preserve registration order because every entry carries the same priority.
            games = _games.Entries().Select(entry => entry.Provider).ToArray();
            providers = _providers.Entries()
                .Select(entry => new ProviderSnapshot(
                    entry.Provider,
                    _providerOwners.TryGetValue(entry.Provider, out var ownership)
                        ? ownership
                        : null))
                .ToArray();
            authorizer = _contributionAuthorizer;
        }

        // Authorize every provider before any provider code runs; one isolated or unknown
        // contribution refuses the whole read fail-closed instead of being skipped silently.
        foreach (var provider in providers)
            AuthorizeProvider(provider, authorizer);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        var conflicts = new List<GameStatusConflict>();
        var snapshot = new List<IGameStatus>(games.Length);
        foreach (var game in games)
        {
            if (seen.Add(game.Id))
            {
                snapshot.Add(game);
                sources[game.Id] = "static";
            }
            else
            {
                conflicts.Add(new GameStatusConflict(game.Id, sources[game.Id], "static"));
            }
        }

        if (providers.Length > 0)
        {
            // Providers are independent and local; querying them concurrently stops one slow
            // source from serializing every other card. A throwing provider is skipped so it
            // cannot hide the games other sources own.
            var lists = await Task.WhenAll(
                    providers.Select(provider => SafeListAsync(provider.Provider, ct)))
                .ConfigureAwait(false);
            for (var index = 0; index < lists.Length; index++)
            {
                var source = "provider:" + providers[index].Provider.GetType().Name;
                foreach (var game in lists[index])
                {
                    // Providers are external data; a null entry or an id the registry itself
                    // would refuse must not turn a status read into an exception.
                    if (game is null || string.IsNullOrWhiteSpace(game.Id))
                        continue;
                    // A provider can return different instances on every read. Authorize each
                    // returned contribution before it reaches any caller so a trusted provider
                    // cannot hand out an isolated module's game after the placement gate.
                    authorizer?.Invoke(game, GamesListOperation);
                    if (seen.Add(game.Id))
                    {
                        snapshot.Add(game);
                        sources[game.Id] = source;
                    }
                    else
                    {
                        conflicts.Add(new GameStatusConflict(game.Id, sources[game.Id], source));
                    }
                }
            }
        }

        lock (_gate)
            _conflicts = conflicts;
        return snapshot;
    }

    /// <summary>Static games only; never invokes a dynamic provider. Loader bookkeeping and staged
    /// commits use this while isolated providers are present but must not be run.</summary>
    internal IReadOnlyList<IGameStatus> StaticGamesSnapshot()
    {
        lock (_gate)
            return _games.Entries().Select(entry => entry.Provider).ToArray();
    }

    private static void AuthorizeProvider(
        ProviderSnapshot provider,
        Action<object, string>? authorizer)
    {
        if (provider.Ownership is { Isolated: true } isolated)
        {
            throw Refusal(
                SandboxUnavailable,
                $"Module '{isolated.ModuleId}' contribution "
                + $"'{provider.Provider.GetType().FullName}' requires the sandbox for operation "
                + $"'{GamesListOperation}'; sandbox worker admission is closed in this build.",
                isolated.ModuleId,
                GamesListOperation);
        }
        authorizer?.Invoke(provider.Provider, GamesListOperation);
    }

    private static ApiException Refusal(
        string code,
        string message,
        string moduleId,
        string operation) =>
        new(new ApiError(
            code,
            message,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["moduleId"] = moduleId,
                ["operation"] = operation,
            }));

    /// <inheritdoc />
    public IReadOnlyCollection<string> StaticIds
    {
        get
        {
            lock (_gate)
                return _games.Entries().Select(entry => entry.Key).ToArray();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<GameStatusConflict> ListConflicts()
    {
        lock (_gate)
            return _conflicts;
    }

    private static async Task<IReadOnlyList<IGameStatus>> SafeListAsync(
        IGameStatusProvider provider,
        CancellationToken ct)
    {
        try
        {
            return await provider.ListAsync(ct).ConfigureAwait(false) ?? [];
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [];
        }
    }
}
