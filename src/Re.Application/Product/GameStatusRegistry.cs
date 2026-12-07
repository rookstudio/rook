namespace Re.Product;

/// <summary>The live registry a composition seeds before modules load. Static contributions and
/// dynamic providers are kept separately so an external source can be added or removed without
/// disturbing module-owned entries, and every read flattens both into a fresh snapshot.</summary>
public sealed class GameStatusRegistry : IGameStatusRegistry
{
    private readonly Lock _gate = new();
    private readonly List<IGameStatus> _games = [];
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly List<IGameStatusProvider> _providers = [];
    private long _revision;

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
    public void Add(IGameStatus game)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(game.Id);

        EventHandler? changed;
        lock (_gate)
        {
            // First registration wins: a provider later returning the same id must not duplicate a
            // card, and a redundant static registration is not a mutation.
            if (!_ids.Add(game.Id))
                return;
            _games.Add(game);
            _revision++;
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void AddProvider(IGameStatusProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        EventHandler? changed;
        lock (_gate)
        {
            if (_providers.Contains(provider))
                return;
            _providers.Add(provider);
            _revision++;
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public bool Remove(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return false;

        EventHandler? changed;
        lock (_gate)
        {
            if (!_ids.Remove(gameId))
                return false;
            _games.RemoveAll(game => string.Equals(game.Id, gameId, StringComparison.Ordinal));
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
        IGameStatusProvider[] providers;
        lock (_gate)
        {
            // A snapshot keeps a provider added during the read from changing the enumeration, and
            // puts every provider query on the same revision as the static copy.
            games = [.. _games];
            providers = [.. _providers];
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var snapshot = new List<IGameStatus>(games.Length);
        foreach (var game in games)
        {
            if (seen.Add(game.Id))
                snapshot.Add(game);
        }

        if (providers.Length > 0)
        {
            // Providers are independent and local; querying them concurrently stops one slow
            // source from serializing every other card. A throwing provider is skipped so it
            // cannot hide the games other sources own.
            var lists = await Task.WhenAll(providers.Select(provider => SafeListAsync(provider, ct)))
                .ConfigureAwait(false);
            foreach (var list in lists)
            {
                foreach (var game in list)
                {
                    if (seen.Add(game.Id))
                        snapshot.Add(game);
                }
            }
        }

        return snapshot;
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
